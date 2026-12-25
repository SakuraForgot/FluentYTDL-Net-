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
    string CacheIdentityKey);

public sealed class CookieRunfileLease : IDisposable
{
    public CookieRunfileLease(string filePath, string? profileId)
    {
        FilePath = filePath;
        ProfileId = profileId;
    }

    public string FilePath { get; }
    public string? ProfileId { get; }

    public void Dispose()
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

/// <summary>
/// Manages per-platform DPAPI-encrypted Netscape cookies, temporary anonymous mode,
/// manual <c>cookies.txt</c> validation/sanitization, and throwaway BOM-free writable runfile leases.
/// </summary>
public sealed class AuthService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string[] YouTubeCoreCookies = ["LOGIN_INFO", "SID", "SAPISID", "__Secure-1PSID"];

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

    public async Task<CookieImportResult> SaveCapturedCookiesAsync(
        AccountPlatformKind platform,
        string label,
        IReadOnlyList<CookieEntryData> cookies,
        string? existingProfileId = null,
        CancellationToken ct = default)
    {
        List<CookieEntryData> allowed = cookies.Where(c => IsDomainAllowed(platform, c.Domain)).ToList();
        if (!HasValidCoreMarker(platform, allowed))
        {
            return new CookieImportResult(false, null, 0, "cookie_import_missing_core_marker", "Required domain authentication cookies were not found.");
        }

        string formatted = FormatNetscapeCookies(allowed);
        return await EncryptAndPersistAsync(platform, label, formatted, allowed.Count, existingProfileId, ct).ConfigureAwait(false);
    }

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
        return await EncryptAndPersistAsync(platform, label, formatted, parsed.Count, existingProfileId, ct).ConfigureAwait(false);
    }

    public async Task<AccountAuthStatus> GetAuthStatusAsync(AccountPlatformKind platform, CancellationToken ct = default)
    {
        IReadOnlyList<AccountProfileRecord> profiles = await _db.ListAccountProfilesAsync(platform, ct).ConfigureAwait(false);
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
            target with { SabrOnly = sabrOnly, UpdatedAtUtc = DateTimeOffset.UtcNow },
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

        await _db.UpsertAccountProfileAsync(target with { IsActive = true, UpdatedAtUtc = DateTimeOffset.UtcNow }, ct).ConfigureAwait(false);
        if (_pot is not null && platform == AccountPlatformKind.YouTube)
        {
            await _pot.InvalidateCachesAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task<ResolvedExecutionAuth> ResolveExecutionAuthAsync(
        AccountPlatformKind platform,
        bool? forceGuestMode = null,
        CancellationToken ct = default)
    {
        AccountProfileRecord? active = await GetActiveProfileAsync(platform, ct).ConfigureAwait(false);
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
            : $"{active!.ProfileId}:{active.UpdatedAtUtc.ToUnixTimeSeconds()}:{sabrIdentityFlag}";

        return new ResolvedExecutionAuth(
            Platform: platform,
            SavedProfile: active,
            IsEffectiveGuest: isGuest,
            IsTemporaryGuestMode: tempAnon,
            EffectiveSabrOnly: effectiveSabr,
            ScopeKey: scopeKey,
            CacheIdentityKey: cacheIdentity);
    }

    public async Task<(CookieRunfileLease? Lease, string? DecryptError)> LeaseWritableCookieRunfileAsync(
        AccountPlatformKind platform,
        CancellationToken ct = default,
        bool forceGuest = false)
    {
        if (forceGuest || (platform == AccountPlatformKind.YouTube && _settings.GetSnapshot().TemporaryAnonymousMode))
        {
            return (null, null);
        }

        AccountProfileRecord? active = await GetActiveProfileAsync(platform, ct).ConfigureAwait(false);
        if (active is null)
        {
            return (null, null);
        }

        (bool ok, string? netscapeText, string? error) = TryDecryptProfile(active);
        if (!ok || string.IsNullOrWhiteSpace(netscapeText))
        {
            return (null, error ?? "dpapi_decrypt_failed");
        }

        Directory.CreateDirectory(_paths.TempDir);
        string tempPath = Path.Combine(_paths.TempDir, $"cookies_run_{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(tempPath, netscapeText, Utf8NoBom, ct).ConfigureAwait(false);
        // Explicitly ensure writable so yt-dlp's exit-time cookie jar writeback succeeds.
        File.SetAttributes(tempPath, FileAttributes.Normal);
        return (new CookieRunfileLease(tempPath, active.ProfileId), null);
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
        string fullPath = Path.Combine(_paths.AuthDir, dpapiFileName);

        byte[] plainBytes = Utf8NoBom.GetBytes(netscapeText);
        byte[] encrypted = ProtectBytesWindows(plainBytes);
        Directory.CreateDirectory(_paths.AuthDir);
        string tmp = fullPath + ".tmp";
        await File.WriteAllBytesAsync(tmp, encrypted, ct).ConfigureAwait(false);
        File.Move(tmp, fullPath, overwrite: true);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        await _db.UpsertAccountProfileAsync(new AccountProfileRecord(
            ProfileId: profileId,
            Platform: platform,
            Label: string.IsNullOrWhiteSpace(label) ? (platform == AccountPlatformKind.X ? "X Account" : "YouTube Account") : label.Trim(),
            DpapiFileName: dpapiFileName,
            SabrOnly: false,
            IsActive: true,
            CreatedAtUtc: now,
            UpdatedAtUtc: now), ct).ConfigureAwait(false);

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
