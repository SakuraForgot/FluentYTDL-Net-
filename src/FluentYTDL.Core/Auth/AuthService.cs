using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using FluentYTDL.Core.Toolchain;
using FluentYTDL.Core.Sabr;

namespace FluentYTDL.Core.Auth;

public sealed record CookieEntryData(
    string Domain,
    bool IncludeSubdomains,
    string Path,
    bool IsSecure,
    long ExpiresUnixSeconds,
    string Name,
    string Value);

public sealed record ResolvedExecutionAuth(
    AccountPlatformKind Platform,
    AccountProfileRecord? SavedProfile,
    bool IsEffectiveGuest,
    bool IsTemporaryGuestMode,
    bool EffectiveSabrOnly,
    string ScopeKey,
    string CacheIdentityKey,
    bool BoundAccountMissing = false);

/// <summary>Who signed in, read from the signed-in page. Every part may be missing.</summary>
public sealed record AccountIdentity(
    string? ExternalId,
    string? DisplayName,
    string? Handle,
    string? AvatarDataUri);

/// <param name="ObsoleteBrowserProfile">WebView2 profile that no account uses any more; the host deletes it.</param>
public sealed record BrowserSignInResult(
    CookieImportResult Import,
    string? ObsoleteBrowserProfile);

/// <summary>A throwaway cookie file for one yt-dlp run. yt-dlp rewrites it on exit.</summary>
public sealed class CookieRunfileLease : IDisposable
{
    private readonly bool _hadLoginInfo;
    private readonly Action<CookieRunfileLease>? _onRelease;
    private int _disposed;

    public CookieRunfileLease(
        string filePath,
        string? profileId,
        string originalText = "",
        Action<CookieRunfileLease>? onRelease = null)
    {
        FilePath = filePath;
        ProfileId = profileId;
        OriginalText = originalText;
        _hadLoginInfo = HasCookie(originalText, "LOGIN_INFO");
        _onRelease = onRelease;
    }

    public string FilePath { get; }
    public string? ProfileId { get; }
    public DateTimeOffset LeasedAtUtc { get; } = DateTimeOffset.UtcNow;
    internal string OriginalText { get; }

    /// <summary>
    /// YouTube ended the session during the run: it cleared LOGIN_INFO and kept the rest.
    /// yt-dlp only warns about this, so the run may still have succeeded, but as a signed-out visitor.
    /// </summary>
    public bool SessionLost => _hadLoginInfo
        && ReadCurrentText() is string now
        && HasCookie(now, "SAPISID")
        && !HasCookie(now, "LOGIN_INFO");

    internal string? ReadCurrentText()
    {
        try
        {
            return File.ReadAllText(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _onRelease?.Invoke(this);
        }
        finally
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    File.SetAttributes(FilePath, FileAttributes.Normal);
                    File.Delete(FilePath);
                }
            }
            catch
            {
                // Best-effort scrub; TempOrphanCleaner sweeps stragglers.
            }
        }
    }

    private static bool HasCookie(string netscapeText, string name) =>
        netscapeText.Split('\n').Any(line =>
        {
            string[] parts = line.TrimEnd('\r').Split('\t');
            return parts.Length >= 7 && parts[5] == name && parts[6].Length > 0;
        });
}

/// <summary>
/// Manages per-platform DPAPI-encrypted Netscape cookies, temporary anonymous mode,
/// manual <c>cookies.txt</c> validation/sanitization, and throwaway BOM-free writable runfile leases.
/// </summary>
public sealed class AuthService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string[] YouTubeCoreCookies = ["LOGIN_INFO", "SID", "SAPISID", "__Secure-1PSID"];
    private static readonly string[] SessionCookieNames =
        ["LOGIN_INFO", "SID", "SAPISID", "__Secure-1PSID", "__Secure-3PSID", "auth_token", "ct0"];
    private static readonly string[] YouTubeInteractiveSessionCoreCookies = ["__Secure-1PSID", "SAPISID", "SID"];

    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly SqliteDatabase _db;
    private readonly PotSupervisor? _pot;

    public AuthService(
        AppPaths paths,
        SettingsService settings,
        SqliteDatabase db,
        PotSupervisor? pot = null,
        YouTubeSabrPolicy? sabrPolicy = null)
    {
        _paths = paths;
        _settings = settings;
        _db = db;
        _pot = pot;
        Sabr = new SabrSessionTracker(sabrPolicy);
    }

    public SabrSessionTracker Sabr { get; }

    public AccountUseGate UseGate { get; } = new();

    /// <summary>A finished yt-dlp run came back signed out, even if it succeeded.</summary>
    public event Action<CookieRunfileLease>? SessionLost;

    public bool GuestSessionSabrOnly => Sabr.GuestSessionSabrOnly;

    public void SetGuestSessionSabrOnly(bool value) => Sabr.SetGuestSessionSabrOnly(value);

    public void ResetGuestSessionSabrOnly() => Sabr.ResetGuestSessionSabrOnly();

    public static string FormatNetscapeCookies(IEnumerable<CookieEntryData> cookies)
    {
        Dictionary<string, string> deduped = new(StringComparer.Ordinal);
        foreach (CookieEntryData c in cookies)
        {
            if (string.IsNullOrEmpty(c.Domain) || string.IsNullOrEmpty(c.Name))
            {
                continue;
            }

            string domain = c.Domain.Trim();
            string includeSub = domain.StartsWith('.') ? "TRUE" : "FALSE";
            string path = string.IsNullOrEmpty(c.Path) ? "/" : c.Path;
            string secure = c.IsSecure ? "TRUE" : "FALSE";
            // Preserve session cookies as expires=0 (D46); never fabricate +365 days.
            long expires = c.ExpiresUnixSeconds < 0 ? 0 : c.ExpiresUnixSeconds;
            string cleanVal = (c.Value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            deduped[$"{domain}|{path}|{c.Name}"] = $"{domain}\t{includeSub}\t{path}\t{secure}\t{expires}\t{c.Name}\t{cleanVal}";
        }

        var sb = new StringBuilder("# Netscape HTTP Cookie File\n");
        foreach (string line in deduped.Values)
        {
            sb.Append(line).Append('\n');
        }

        return sb.ToString();
    }

    public static (IReadOnlyList<CookieEntryData> Filtered, string? ErrorCode) ParseAndFilterNetscapeCookies(
        AccountPlatformKind platform,
        string rawText,
        long? nowUnixSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return ([], "cookie_import_empty");
        }

        string trimmed = rawText.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            return ([], "cookie_import_json_rejected");
        }

        long nowUnix = nowUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        List<CookieEntryData> parsed = [];
        string[] lines = rawText.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            bool isHttpOnlyComment = line.StartsWith("#HttpOnly_", StringComparison.OrdinalIgnoreCase);
            if (!isHttpOnlyComment && line.StartsWith('#'))
            {
                continue;
            }

            string effective = isHttpOnlyComment ? line[10..] : line;
            string[] cols = effective.Split('\t');
            if (cols.Length < 7)
            {
                continue;
            }

            string domain = cols[0].Trim();
            if (!IsDomainAllowed(platform, domain))
            {
                continue;
            }

            string path = string.IsNullOrWhiteSpace(cols[2]) ? "/" : cols[2].Trim();
            bool isSecure = string.Equals(cols[3].Trim(), "TRUE", StringComparison.OrdinalIgnoreCase);
            long expires = 0;
            if (!string.IsNullOrWhiteSpace(cols[4]) && long.TryParse(cols[4].Trim(), CultureInfo.InvariantCulture, out long expVal))
            {
                expires = expVal;
            }

            if (expires > 0 && expires < nowUnix)
            {
                continue;
            }

            string name = cols[5].Trim();
            string value = cols[6];
            if (string.IsNullOrEmpty(name) || string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            parsed.Add(new CookieEntryData(
                domain,
                domain.StartsWith('.'),
                path,
                isSecure,
                expires,
                name,
                value));
        }

        if (parsed.Count == 0)
        {
            return ([], "cookie_import_no_matching_rows");
        }

        if (!HasValidCoreMarker(platform, parsed))
        {
            return ([], "cookie_import_missing_core_marker");
        }

        return (parsed, null);
    }

    public static bool HasValidCoreMarker(AccountPlatformKind platform, IReadOnlyList<CookieEntryData> cookies)
    {
        if (platform == AccountPlatformKind.YouTube)
        {
            return cookies.Any(c =>
                c.Domain.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(c.Value)
                && (YouTubeCoreCookies.Contains(c.Name, StringComparer.Ordinal)
                    || c.Name.StartsWith("YTSESSION-", StringComparison.Ordinal)));
        }

        bool hasAuthToken = cookies.Any(c =>
            (c.Domain.EndsWith("x.com", StringComparison.OrdinalIgnoreCase) || c.Domain.EndsWith("twitter.com", StringComparison.OrdinalIgnoreCase))
            && string.Equals(c.Name, "auth_token", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(c.Value));
        bool hasCt0 = cookies.Any(c =>
            (c.Domain.EndsWith("x.com", StringComparison.OrdinalIgnoreCase) || c.Domain.EndsWith("twitter.com", StringComparison.OrdinalIgnoreCase))
            && string.Equals(c.Name, "ct0", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(c.Value));
        return hasAuthToken && hasCt0;
    }

    public static bool HasCompleteInteractiveYouTubeSession(
        IReadOnlyList<CookieEntryData> cookies,
        long? nowUnixSeconds = null)
    {
        long nowUnix = nowUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool hasLoginInfo = cookies.Any(c =>
            c.Domain.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)
            && string.Equals(c.Name, "LOGIN_INFO", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(c.Value)
            && (c.ExpiresUnixSeconds <= 0 || c.ExpiresUnixSeconds >= nowUnix));

        if (!hasLoginInfo)
        {
            return false;
        }

        return cookies.Any(c =>
            IsDomainAllowed(AccountPlatformKind.YouTube, c.Domain)
            && YouTubeInteractiveSessionCoreCookies.Contains(c.Name, StringComparer.Ordinal)
            && !string.IsNullOrWhiteSpace(c.Value)
            && (c.ExpiresUnixSeconds <= 0 || c.ExpiresUnixSeconds >= nowUnix));
    }

    /// <summary>The user signed in, imported cookies or chose another account. Not raised when a session is renewed in the background.</summary>
    public event Action<AccountPlatformKind>? AccountReady;

    public async Task<CookieImportResult> SaveCapturedCookiesAsync(
        AccountPlatformKind platform,
        string label,
        IReadOnlyList<CookieEntryData> cookies,
        string? existingProfileId = null,
        CancellationToken ct = default)
    {
        List<CookieEntryData> allowed = FilterUsable(platform, cookies);
        if (!HasValidCoreMarker(platform, allowed))
        {
            return new CookieImportResult(false, null, 0, "cookie_import_missing_core_marker", "Required domain authentication cookies were not found.");
        }

        string formatted = FormatNetscapeCookies(allowed);
        return await EncryptAndPersistAsync(platform, label, formatted, allowed.Count, existingProfileId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves a finished browser sign-in. The same platform account always updates its one record, whichever
    /// button the user pressed; signing in to a different account than <paramref name="requestedProfileId"/> adds one.
    /// </summary>
    public async Task<BrowserSignInResult> SaveBrowserSignInAsync(
        AccountPlatformKind platform,
        IReadOnlyList<CookieEntryData> cookies,
        AccountIdentity? identity,
        string browserProfileName,
        string? requestedProfileId = null,
        CancellationToken ct = default)
    {
        string? idHash = HashExternalId(platform, identity?.ExternalId);
        IReadOnlyList<AccountProfileRecord> all = await _db.ListAccountProfilesAsync(platform, ct).ConfigureAwait(false);
        AccountProfileRecord? requested = all.FirstOrDefault(p => string.Equals(p.ProfileId, requestedProfileId, StringComparison.Ordinal));
        AccountProfileRecord? target = idHash is null
            ? requested
            : all.FirstOrDefault(p => string.Equals(p.ExternalIdHash, idHash, StringComparison.Ordinal))
                ?? (requested is { ExternalIdHash: null } ? requested : null);

        string displayName = CleanName(identity?.DisplayName) ?? target?.DisplayName ?? DefaultLabel(platform);
        CookieImportResult saved = await SaveCapturedCookiesAsync(platform, displayName, cookies, target?.ProfileId, ct).ConfigureAwait(false);
        if (!saved.Success || saved.ProfileId is null)
        {
            return new BrowserSignInResult(saved, browserProfileName);
        }

        AccountProfileRecord record = (await FindProfileAsync(saved.ProfileId, ct).ConfigureAwait(false))!;
        bool followsAccountName = target is null
            || target.Label == target.DisplayName
            || target.Label == DefaultLabel(platform);
        await _db.UpsertAccountProfileAsync(
            record with
            {
                Label = followsAccountName ? displayName : target!.Label,
                DisplayName = CleanName(identity?.DisplayName) ?? target?.DisplayName,
                Handle = CleanName(identity?.Handle) ?? target?.Handle,
                AvatarDataUri = identity?.AvatarDataUri ?? target?.AvatarDataUri,
                ExternalIdHash = idHash ?? target?.ExternalIdHash,
                Source = AccountSourceKind.Browser,
                BrowserProfileName = browserProfileName,
                SessionState = AccountSessionState.Ready,
                LastRenewedAtUtc = DateTimeOffset.UtcNow,
            },
            ct).ConfigureAwait(false);

        AccountReady?.Invoke(platform);
        string? obsolete = target?.BrowserProfileName;
        return new BrowserSignInResult(
            saved,
            string.Equals(obsolete, browserProfileName, StringComparison.Ordinal) ? null : obsolete);
    }

    /// <summary>
    /// Takes over what a renewal found. The vault only changes for a complete session of the same account,
    /// so a failed renewal never costs working cookies.
    /// </summary>
    public async Task<RenewalOutcome> ApplyRenewalAsync(
        AccountProfileRecord account,
        RenewalCapture capture,
        DateTimeOffset now,
        CancellationToken ct = default)
    {
        RenewalOutcome outcome = capture.Outcome;
        List<CookieEntryData> cookies = FilterUsable(account.Platform, capture.Cookies);
        if (outcome == RenewalOutcome.SignedIn)
        {
            if (IsDifferentAccount(account, capture.Identity))
            {
                outcome = RenewalOutcome.SignedOut;
            }
            else if (!HasCompleteSession(account.Platform, cookies))
            {
                outcome = RenewalOutcome.Unreachable;
            }
        }

        if (outcome != RenewalOutcome.SignedIn)
        {
            AccountSessionState state = outcome == RenewalOutcome.SignedOut || account.SessionState == AccountSessionState.SignInRequired
                ? AccountSessionState.SignInRequired
                : AccountSessionState.Stale;
            await _db.UpdateAccountSessionAsync(account, state, null, null, null, null, ct).ConfigureAwait(false);
            return outcome;
        }

        // The record first: it refuses an account that was deleted or signed in again while the browser was open.
        bool current = await _db.UpdateAccountSessionAsync(
            account,
            AccountSessionState.Ready,
            now,
            CleanName(capture.Identity?.DisplayName),
            CleanName(capture.Identity?.Handle),
            capture.Identity?.AvatarDataUri,
            ct).ConfigureAwait(false);
        if (current)
        {
            await WriteVaultAsync(account.DpapiFileName, FormatNetscapeCookies(cookies), ct).ConfigureAwait(false);
        }

        return outcome;
    }

    private static List<CookieEntryData> FilterUsable(AccountPlatformKind platform, IReadOnlyList<CookieEntryData> cookies)
    {
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return cookies
            .Where(c => IsDomainAllowed(platform, c.Domain)
                && !string.IsNullOrWhiteSpace(c.Name)
                && !string.IsNullOrWhiteSpace(c.Value)
                && (c.ExpiresUnixSeconds <= 0 || c.ExpiresUnixSeconds >= nowUnix))
            .ToList();
    }

    public static bool HasCompleteSession(AccountPlatformKind platform, IReadOnlyList<CookieEntryData> cookies) =>
        platform == AccountPlatformKind.YouTube
            ? HasCompleteInteractiveYouTubeSession(cookies)
            : HasValidCoreMarker(platform, cookies);

    public Task<IReadOnlyList<AccountProfileRecord>> ListProfilesAsync(AccountPlatformKind? platform, CancellationToken ct = default) =>
        _db.ListAccountProfilesAsync(platform, ct);

    /// <summary>Forgets an account and its cookies. Returns the WebView2 profile the host must delete, if it had one.</summary>
    public async Task<string?> DeleteProfileAsync(string profileId, CancellationToken ct = default)
    {
        AccountProfileRecord? target = await FindProfileAsync(profileId, ct).ConfigureAwait(false);
        if (target is null)
        {
            return null;
        }

        File.Delete(Path.Combine(_paths.AuthDir, target.DpapiFileName));
        await _db.DeleteAccountProfileAsync(profileId, ct).ConfigureAwait(false);
        if (_pot is not null && target.IsActive && target.Platform == AccountPlatformKind.YouTube)
        {
            await _pot.InvalidateCachesAsync(ct).ConfigureAwait(false);
        }

        return target.BrowserProfileName;
    }

    /// <summary>Renames an account. An empty name goes back to the name of the platform account.</summary>
    public async Task RenameProfileAsync(string profileId, string label, CancellationToken ct = default)
    {
        AccountProfileRecord? target = await FindProfileAsync(profileId, ct).ConfigureAwait(false);
        if (target is not null)
        {
            string name = CleanName(label) ?? target.DisplayName ?? DefaultLabel(target.Platform);
            await _db.UpsertAccountProfileAsync(target with { Label = name }, ct).ConfigureAwait(false);
        }
    }

    public async Task<AccountProfileRecord?> FindProfileAsync(string profileId, CancellationToken ct = default)
    {
        IReadOnlyList<AccountProfileRecord> all = await _db.ListAccountProfilesAsync(null, ct).ConfigureAwait(false);
        return all.FirstOrDefault(p => string.Equals(p.ProfileId, profileId, StringComparison.Ordinal));
    }

    private static string DefaultLabel(AccountPlatformKind platform) =>
        platform == AccountPlatformKind.X ? "X Account" : "YouTube Account";

    private static string? CleanName(string? name)
    {
        string trimmed = name?.Trim() ?? string.Empty;
        return trimmed.Length == 0 ? null : trimmed.Length > 80 ? trimmed[..80] : trimmed;
    }

    /// <summary>False when either side is unknown: an unreadable name must not get in the way of signing in.</summary>
    public static bool IsDifferentAccount(AccountProfileRecord account, AccountIdentity? identity) =>
        account.ExternalIdHash is not null
        && HashExternalId(account.Platform, identity?.ExternalId) is string hash
        && hash != account.ExternalIdHash;

    private static string? HashExternalId(AccountPlatformKind platform, string? externalId) =>
        string.IsNullOrWhiteSpace(externalId)
            ? null
            : Convert.ToHexStringLower(SHA256.HashData(Utf8NoBom.GetBytes($"FluentYTDL:{platform}:{externalId.Trim()}")));

    public async Task<CookieImportResult> ImportCookieTextAsync(
        AccountPlatformKind platform,
        string label,
        string rawNetscapeText,
        string? existingProfileId = null,
        CancellationToken ct = default)
    {
        (IReadOnlyList<CookieEntryData> parsed, string? errCode) = ParseAndFilterNetscapeCookies(platform, rawNetscapeText);
        if (errCode is not null)
        {
            return new CookieImportResult(false, null, 0, errCode, errCode);
        }

        string formatted = FormatNetscapeCookies(parsed);
        CookieImportResult saved = await EncryptAndPersistAsync(platform, label, formatted, parsed.Count, existingProfileId, ct).ConfigureAwait(false);
        if (saved.Success)
        {
            AccountReady?.Invoke(platform);
        }

        return saved;
    }

    public async Task<AccountAuthStatus> GetAuthStatusAsync(AccountPlatformKind platform, CancellationToken ct = default)
    {
        IReadOnlyList<AccountProfileRecord> stored = await _db.ListAccountProfilesAsync(platform, ct).ConfigureAwait(false);
        List<AccountProfileRecord> profiles = stored
            .Select(p => p with
            {
                SessionState = p.Source == AccountSourceKind.Imported ? AccountSessionState.Imported
                    : UseGate.IsRenewing(p.ProfileId) ? AccountSessionState.Refreshing
                    : p.SessionState,
            })
            .ToList();
        AccountProfileRecord? active = profiles.FirstOrDefault(p => p.IsActive) ?? profiles.FirstOrDefault();
        bool anon = platform == AccountPlatformKind.YouTube && _settings.GetSnapshot().TemporaryAnonymousMode;

        if (active is null)
        {
            return new AccountAuthStatus(null, platform, false, 0, false, false, anon, null, null, profiles);
        }

        (bool ok, string? text, string? err) = TryDecryptProfile(active);
        if (!ok || text is null)
        {
            return new AccountAuthStatus(
                active.ProfileId,
                platform,
                HasSavedCookie: File.Exists(Path.Combine(_paths.AuthDir, active.DpapiFileName)),
                0,
                HasValidAuthMarker: false,
                active.SabrOnly,
                anon,
                active.UpdatedAtUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                err,
                profiles);
        }

        (IReadOnlyList<CookieEntryData> parsed, _) = ParseAndFilterNetscapeCookies(platform, text);
        return new AccountAuthStatus(
            active.ProfileId,
            platform,
            HasSavedCookie: true,
            parsed.Count,
            HasValidAuthMarker: HasValidCoreMarker(platform, parsed),
            active.SabrOnly,
            anon,
            active.UpdatedAtUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            null,
            profiles);
    }

    public async Task<AccountProfileRecord?> GetActiveProfileAsync(AccountPlatformKind platform, CancellationToken ct = default)
    {
        IReadOnlyList<AccountProfileRecord> profiles = await _db.ListAccountProfilesAsync(platform, ct).ConfigureAwait(false);
        return profiles.FirstOrDefault(p => p.IsActive) ?? profiles.FirstOrDefault();
    }

    public async Task MarkProfileSabrOnlyAsync(string profileId, bool sabrOnly, CancellationToken ct = default)
    {
        IReadOnlyList<AccountProfileRecord> all = await _db.ListAccountProfilesAsync(null, ct).ConfigureAwait(false);
        AccountProfileRecord? target = all.FirstOrDefault(p => string.Equals(p.ProfileId, profileId, StringComparison.Ordinal));
        if (target is null || target.SabrOnly == sabrOnly)
        {
            return;
        }

        await _db.UpsertAccountProfileAsync(
            target with { SabrOnly = sabrOnly },
            ct).ConfigureAwait(false);
    }

    public async Task SwitchActiveProfileAsync(AccountPlatformKind platform, string profileId, CancellationToken ct = default)
    {
        IReadOnlyList<AccountProfileRecord> all = await _db.ListAccountProfilesAsync(platform, ct).ConfigureAwait(false);
        AccountProfileRecord? target = all.FirstOrDefault(p => string.Equals(p.ProfileId, profileId, StringComparison.Ordinal));
        if (target is null)
        {
            return;
        }

        await _db.UpsertAccountProfileAsync(target with { IsActive = true }, ct).ConfigureAwait(false);
        if (_pot is not null && platform == AccountPlatformKind.YouTube)
        {
            await _pot.InvalidateCachesAsync(ct).ConfigureAwait(false);
        }

        AccountReady?.Invoke(platform);
    }

    public async Task<ResolvedExecutionAuth> ResolveExecutionAuthAsync(
        AccountPlatformKind platform,
        bool? forceGuestMode = null,
        CancellationToken ct = default,
        string? boundProfileId = null)
    {
        AccountProfileRecord? active = await ResolveProfileAsync(platform, boundProfileId, ct).ConfigureAwait(false);
        bool tempAnon = platform == AccountPlatformKind.YouTube && _settings.GetSnapshot().TemporaryAnonymousMode;
        bool isGuest = (platform == AccountPlatformKind.YouTube && (forceGuestMode == true || tempAnon))
            || active is null;
        bool effectiveSabr = Sabr.ResolveEffectiveSabrOnly(isGuest, platform, active);
        bool sabrIdentityFlag = isGuest
            ? effectiveSabr
            : (Sabr.Policy.Enabled && active!.SabrOnly);
        string scopeKey = isGuest ? "anon" : active!.ProfileId;
        string cacheIdentity = isGuest
            ? $"anon:{sabrIdentityFlag}"
            : $"{active!.ProfileId}:{active.LoginGeneration}:{sabrIdentityFlag}";

        return new ResolvedExecutionAuth(
            Platform: platform,
            SavedProfile: active,
            IsEffectiveGuest: isGuest,
            IsTemporaryGuestMode: tempAnon,
            EffectiveSabrOnly: effectiveSabr,
            ScopeKey: scopeKey,
            CacheIdentityKey: cacheIdentity,
            BoundAccountMissing: active is null && !string.IsNullOrEmpty(boundProfileId) && forceGuestMode != true && !tempAnon);
    }

    /// <summary>Account id for a new task: the one that parsed the media if it still exists, else the active one.</summary>
    public async Task<string?> ResolveBindingAsync(AccountPlatformKind platform, string? parsedByProfileId, CancellationToken ct = default)
    {
        IReadOnlyList<AccountProfileRecord> all = await _db.ListAccountProfilesAsync(platform, ct).ConfigureAwait(false);
        AccountProfileRecord? parsedBy = all.FirstOrDefault(p => string.Equals(p.ProfileId, parsedByProfileId, StringComparison.Ordinal));
        return (parsedBy ?? all.FirstOrDefault(p => p.IsActive) ?? all.FirstOrDefault())?.ProfileId;
    }

    /// <summary>The account a task is bound to, or the active one. A deleted account never falls back to another.</summary>
    private Task<AccountProfileRecord?> ResolveProfileAsync(AccountPlatformKind platform, string? boundProfileId, CancellationToken ct) =>
        string.IsNullOrEmpty(boundProfileId)
            ? GetActiveProfileAsync(platform, ct)
            : FindProfileAsync(boundProfileId, ct);

    public async Task<(CookieRunfileLease? Lease, string? DecryptError)> LeaseWritableCookieRunfileAsync(
        AccountPlatformKind platform,
        CancellationToken ct = default,
        bool forceGuest = false,
        string? boundProfileId = null)
    {
        if (forceGuest || (platform == AccountPlatformKind.YouTube && _settings.GetSnapshot().TemporaryAnonymousMode))
        {
            return (null, null);
        }

        AccountProfileRecord? active = await ResolveProfileAsync(platform, boundProfileId, ct).ConfigureAwait(false);
        if (active is null)
        {
            return (null, null);
        }

        // Waits out a renewal of this account, then reads the vault it wrote.
        await UseGate.EnterAsync(active.ProfileId, ct).ConfigureAwait(false);
        try
        {
            (bool ok, string? netscapeText, string? error) = TryDecryptProfile(active);
            if (!ok || string.IsNullOrWhiteSpace(netscapeText))
            {
                UseGate.Leave(active.ProfileId);
                return (null, error ?? "dpapi_decrypt_failed");
            }

            Directory.CreateDirectory(_paths.TempDir);
            string tempPath = Path.Combine(_paths.TempDir, $"cookies_run_{Guid.NewGuid():N}.txt");
            await File.WriteAllTextAsync(tempPath, netscapeText, Utf8NoBom, ct).ConfigureAwait(false);
            // Explicitly ensure writable so yt-dlp's exit-time cookie jar writeback succeeds.
            File.SetAttributes(tempPath, FileAttributes.Normal);
            return (new CookieRunfileLease(tempPath, active.ProfileId, netscapeText, lease => ReleaseLease(active, lease)), null);
        }
        catch
        {
            UseGate.Leave(active.ProfileId);
            throw;
        }
    }

    /// <summary>
    /// A browser account belongs to its browser profile, so yt-dlp's copy is dropped. Imported cookies have no other
    /// owner: YouTube's updates to them live only in the copy, which goes back if it still holds a whole session.
    /// </summary>
    private void ReleaseLease(AccountProfileRecord account, CookieRunfileLease lease)
    {
        try
        {
            if (account.Source != AccountSourceKind.Imported
                || lease.SessionLost
                || lease.ReadCurrentText() is not string text
                || text == lease.OriginalText)
            {
                return;
            }

            (IReadOnlyList<CookieEntryData> cookies, string? error) = ParseAndFilterNetscapeCookies(account.Platform, text);
            (IReadOnlyList<CookieEntryData> before, _) = ParseAndFilterNetscapeCookies(account.Platform, lease.OriginalText);
            HashSet<string> names = cookies.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            bool keptSession = SessionCookieNames.Intersect(before.Select(c => c.Name)).All(names.Contains);

            // Someone else wrote the vault meanwhile (another run, a new import, a deletion): theirs stays.
            if (error is null && keptSession && TryDecryptProfile(account).PlainText == lease.OriginalText)
            {
                WriteVaultAsync(account.DpapiFileName, FormatNetscapeCookies(cookies), CancellationToken.None).GetAwaiter().GetResult();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // The vault keeps the earlier cookies.
        }
        finally
        {
            UseGate.Leave(account.ProfileId);
        }

        if (lease.SessionLost)
        {
            SessionLost?.Invoke(lease);
        }
    }

    private async Task WriteVaultAsync(string dpapiFileName, string netscapeText, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI required.");
        }

        Directory.CreateDirectory(_paths.AuthDir);
        string path = Path.Combine(_paths.AuthDir, dpapiFileName);
        string tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllBytesAsync(tmp, ProtectBytesWindows(Utf8NoBom.GetBytes(netscapeText)), ct).ConfigureAwait(false);
        File.Move(tmp, path, overwrite: true);
    }

    private async Task<CookieImportResult> EncryptAndPersistAsync(
        AccountPlatformKind platform,
        string label,
        string netscapeText,
        int cookieCount,
        string? existingProfileId,
        CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new CookieImportResult(false, null, 0, "dpapi_windows_required", "Windows DPAPI required.");
        }

        string profileId = string.IsNullOrWhiteSpace(existingProfileId)
            ? $"{(platform == AccountPlatformKind.X ? "x" : "yt")}_{Guid.NewGuid():N}"[..16]
            : existingProfileId;
        string dpapiFileName = $"{profileId}.dpapi";
        await WriteVaultAsync(dpapiFileName, netscapeText, ct).ConfigureAwait(false);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        AccountProfileRecord? existing = await FindProfileAsync(profileId, ct).ConfigureAwait(false);
        string cleanLabel = CleanName(label) ?? DefaultLabel(platform);
        await _db.UpsertAccountProfileAsync(
            existing is not null
                ? existing with
                {
                    Label = cleanLabel,
                    IsActive = true,
                    UpdatedAtUtc = now,
                    LoginGeneration = existing.LoginGeneration + 1,
                }
                : new AccountProfileRecord(
                    ProfileId: profileId,
                    Platform: platform,
                    Label: cleanLabel,
                    DpapiFileName: dpapiFileName,
                    SabrOnly: false,
                    IsActive: true,
                    CreatedAtUtc: now,
                    UpdatedAtUtc: now),
            ct).ConfigureAwait(false);

        if (_pot is not null && platform == AccountPlatformKind.YouTube)
        {
            await _pot.InvalidateCachesAsync(ct).ConfigureAwait(false);
        }

        return new CookieImportResult(true, profileId, cookieCount, null, null);
    }

    private (bool Ok, string? PlainText, string? ErrorCode) TryDecryptProfile(AccountProfileRecord profile)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (false, null, "dpapi_windows_required");
        }

        string path = Path.Combine(_paths.AuthDir, profile.DpapiFileName);
        if (!File.Exists(path))
        {
            return (false, null, "cookie_file_missing");
        }

        try
        {
            byte[] encrypted = File.ReadAllBytes(path);
            byte[] plain = UnprotectBytesWindows(encrypted);
            string text = Utf8NoBom.GetString(plain);
            return string.IsNullOrWhiteSpace(text) ? (false, null, "cookie_file_empty") : (true, text, null);
        }
        catch (CryptographicException)
        {
            return (false, null, "dpapi_decrypt_failed");
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    private static bool IsDomainAllowed(AccountPlatformKind platform, string domain)
    {
        if (platform == AccountPlatformKind.YouTube)
        {
            return domain.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)
                || domain.EndsWith("google.com", StringComparison.OrdinalIgnoreCase)
                || domain.EndsWith("youtu.be", StringComparison.OrdinalIgnoreCase);
        }

        return domain.EndsWith("x.com", StringComparison.OrdinalIgnoreCase)
            || domain.EndsWith("twitter.com", StringComparison.OrdinalIgnoreCase);
    }

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectBytesWindows(byte[] plain) =>
        ProtectedData.Protect(plain, optionalEntropy: null, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectBytesWindows(byte[] encrypted) =>
        ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
}
