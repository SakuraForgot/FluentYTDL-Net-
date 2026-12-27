using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;
using FluentYTDL.Core.Sabr;

namespace FluentYTDL.Core.Extraction;

public sealed class ExtractionException(DiagnosisResult diagnosis, string message) : Exception(message)
{
    public DiagnosisResult Diagnosis { get; } = diagnosis;
}

/// <summary>
/// Manages yt-dlp single-video extraction and streaming flat-playlist discovery with
/// in-flight deduplication, multi-dimensional session caching, per-account SABR auto-healing,
/// <c>youtubetab:skip=authcheck</c> retry guards, and platform isolation (YouTube vs X).
/// </summary>
public sealed partial class ExtractionCoordinator
{
    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly AuthService _auth;
    private readonly ToolchainManager _toolchain;
    private readonly PotSupervisor _pot;
    private readonly DiagnosticsEngine _diagnostics;
    private readonly ObservabilityService _observability;
    private readonly NetworkGatekeeper _gatekeeper;
    private readonly ComponentActivityCoordinator? _activity;

    private sealed record CachedPlaylistSnapshot(
        IReadOnlyList<MediaSummary> Items,
        string? PlaylistTitle,
        string? PlaylistUploader);

    private readonly ConcurrentDictionary<string, CanonicalMedia> _sessionCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CachedPlaylistSnapshot> _playlistSessionCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<CanonicalMedia>>> _inFlight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _recordedGuestByFetchKey = new(StringComparer.Ordinal);

    /// <summary>Renews dead account sessions. Without it, a dead session is only reported.</summary>
    public AccountSessionManager? Sessions { get; init; }

    internal Func<string, IReadOnlyList<string>, string, AppPaths, Action<string>?, CancellationToken, Task<ProcessRunResult>>? ProcessRunnerOverride { get; init; }

    internal YouTubeSabrPolicy? SabrPolicy { get; init; }

    private YouTubeSabrPolicy EffectiveSabrPolicy => SabrPolicy ?? _auth.Sabr.Policy;

    public ExtractionCoordinator(
        AppPaths paths,
        SettingsService settings,
        AuthService auth,
        ToolchainManager toolchain,
        PotSupervisor pot,
        DiagnosticsEngine diagnostics,
        ObservabilityService observability,
        NetworkGatekeeper gatekeeper,
        ComponentActivityCoordinator? activity = null)
    {
        _paths = paths;
        _settings = settings;
        _auth = auth;
        _toolchain = toolchain;
        _pot = pot;
        _diagnostics = diagnostics;
        _observability = observability;
        _gatekeeper = gatekeeper;
        _activity = activity;
    }

    public static string StripSabrLinePrefix(string line) =>
        YouTubeSabrModule.StripOutputLinePrefix(line);

    public static IReadOnlyList<string> BuildDiscoveryArguments(
        ParsedUrlTarget target,
        AppSettings settings,
        AppPaths paths,
        ToolchainManager toolchain,
        string potBaseUrl,
        bool potReady,
        bool accountSabrOnly,
        string? cookieRunfilePath,
        bool isPlaylistFlat,
        bool skipPlaylistAuthCheck,
        int? playlistMaxItems = null,
        string? potServerVersion = null,
        YouTubeSabrPolicy? sabrPolicy = null)
    {
        List<string> args =
        [
            "--ignore-config",
            "--no-plugin-dirs",
            "--cache-dir",
            paths.YtDlpCacheDir,
            "--no-playlist",
        ];

        if (isPlaylistFlat)
        {
            args.Remove("--no-playlist");
            args.Add("--flat-playlist");
            args.Add("--yes-playlist");
            args.Add("--lazy-playlist");
            if (playlistMaxItems is > 0)
            {
                args.Add("--playlist-end");
                args.Add(playlistMaxItems.Value.ToString());
            }
            args.Add("-j");
        }
        else
        {
            args.Add("-J");
        }

        string ffmpegDir = Path.GetDirectoryName(toolchain.GetFfmpegPath()) ?? toolchain.GetFfmpegPath();
        if (Directory.Exists(ffmpegDir))
        {
            args.Add("--ffmpeg-location");
            args.Add(AppPaths.StripExtendedLengthPrefix(ffmpegDir));
        }

        ApplyProxyArgs(args, settings);

        if (!string.IsNullOrWhiteSpace(cookieRunfilePath))
        {
            args.Add("--cookies");
            args.Add(cookieRunfilePath);
        }

        // Strict platform boundary: never inject YouTube POT / Deno JS runtime / SABR args onto X (Twitter).
        if (target.Platform == PlatformKind.Youtube)
        {
            string denoExe = toolchain.GetDenoPath();
            if (File.Exists(denoExe))
            {
                args.Add("--js-runtimes");
                args.Add($"deno:{AppPaths.StripExtendedLengthPrefix(denoExe)}");
            }

            if (settings.PotEnabled && potReady && toolchain.IsPotUsable(potServerVersion))
            {
                args.Add("--plugin-dirs");
                args.Add(AppPaths.StripExtendedLengthPrefix(toolchain.GetPotPluginDir()));
                args.Add("--extractor-args");
                args.Add($"youtubepot-bgutilhttp:base_url={potBaseUrl}");
            }
            else
            {
                args.Add("--extractor-args");
                args.Add("youtube:fetch_pot=never");
            }

            YouTubeSabrModule.ApplyClientFallbackArgs(args, accountSabrOnly, sabrPolicy);

            if (skipPlaylistAuthCheck)
            {
                args.Add("--extractor-args");
                args.Add("youtubetab:skip=authcheck");
            }
        }

        (IReadOnlyList<string> extraArgs, _) = CustomArgsSanitizer.ValidateTokens(
            settings.CustomDiscoveryArgs,
            settings.AllowUnsafeCustomArgs);
        args.AddRange(extraArgs);
        args.Add(target.NormalizedUrl);
        return args;
    }

    public static void ApplyProxyArgs(List<string> args, AppSettings settings)
    {
        switch (settings.ProxyMode)
        {
            case ProxyModeKind.Off:
                args.Add("--proxy");
                args.Add(string.Empty);
                break;
            case ProxyModeKind.Http when !string.IsNullOrWhiteSpace(settings.ProxyAddress):
                args.Add("--proxy");
                args.Add(NormalizeCliProxy(settings.ProxyAddress, "http"));
                break;
            case ProxyModeKind.Socks5 when !string.IsNullOrWhiteSpace(settings.ProxyAddress):
                args.Add("--proxy");
                args.Add(NormalizeCliProxy(settings.ProxyAddress, "socks5h"));
                break;
        }
    }

    public async Task<CanonicalMedia> ExtractSingleAsync(
        ParsedUrlTarget target,
        bool bypassCache = false,
        string? flowId = null,
        bool? forceGuestMode = null,
        CancellationToken ct = default,
        string? accountProfileId = null)
    {
        AppSettings settings = _settings.GetSnapshot();
        AccountPlatformKind cookiePlatform = target.Platform == PlatformKind.Twitter
            ? AccountPlatformKind.X
            : AccountPlatformKind.YouTube;
        ResolvedExecutionAuth authState = await _auth.ResolveExecutionAuthAsync(cookiePlatform, forceGuestMode, ct, accountProfileId).ConfigureAwait(false);

        string cacheKey = BuildSingleCacheKey(target, authState.CacheIdentityKey, settings);

        if (!bypassCache && _sessionCache.TryGetValue(cacheKey, out CanonicalMedia? cached))
        {
            return cached;
        }

        Lazy<Task<CanonicalMedia>> entry = _inFlight.GetOrAdd(
            cacheKey,
            _ => new Lazy<Task<CanonicalMedia>>(() => ExecuteSingleCoreAsync(target, cacheKey, forceGuestMode, accountProfileId, flowId, ct)));

        try
        {
            return await entry.Value.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _inFlight.TryRemove(cacheKey, out _);
        }
    }

    private static string BuildSingleCacheKey(ParsedUrlTarget target, string cacheIdentityKey, AppSettings settings) =>
        $"{target.NormalizedUrl}|{target.TargetKind}|{cacheIdentityKey}|{settings.ProxyMode}:{settings.ProxyAddress}|{settings.PotEnabled}|{settings.CustomDiscoveryArgs}";

    private static string BuildPlaylistCacheKey(ParsedUrlTarget target, string cacheIdentityKey, AppSettings settings) =>
        $"{target.NormalizedUrl}|{target.TargetKind}|{cacheIdentityKey}|{settings.ProxyMode}:{settings.ProxyAddress}|{settings.PotEnabled}|{settings.CustomDiscoveryArgs}";

    private static ParsedUrlTarget NormalizeEffectivePlaylistTarget(ParsedUrlTarget target)
    {
        if (target.Platform != PlatformKind.Youtube
            || target.TargetKind != UrlTargetKind.YtCustomPath
            || string.IsNullOrWhiteSpace(target.ChannelIdentifier)
            || !Uri.TryCreate(target.NormalizedUrl, UriKind.Absolute, out Uri? uri))
        {
            return target;
        }

        string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 1
            || (segments.Length == 2 && string.Equals(segments[1], "featured", StringComparison.OrdinalIgnoreCase)))
        {
            return target with
            {
                NormalizedUrl = $"https://{uri.Host}/{target.ChannelIdentifier}/videos",
                ChannelTab = ChannelTabKind.Videos,
            };
        }

        return target;
    }

    private static bool IsMissingOrEmptyChannelTab(ParsedUrlTarget target, string output)
    {
        if (target.Platform != PlatformKind.Youtube
            || (target.TargetKind != UrlTargetKind.YtChannel && target.TargetKind != UrlTargetKind.YtCustomPath))
        {
            return false;
        }

        if (output.Contains("HTTP Error 404", StringComparison.OrdinalIgnoreCase)
            || output.Contains("HTTP Error 410", StringComparison.OrdinalIgnoreCase)
            || output.Contains("This channel does not exist", StringComparison.OrdinalIgnoreCase)
            || output.Contains("has been terminated", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return MissingChannelTabRegex().IsMatch(output)
            || output.Contains("This channel has no videos", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"This channel does not have a [a-z0-9_-]+ tab", RegexOptions.IgnoreCase)]
    private static partial Regex MissingChannelTabRegex();

    private static string BuildFetchGuestKey(CanonicalMedia media) =>
        $"{media.Summary.MediaId}|{media.FetchedAtUtc.ToUnixTimeMilliseconds()}";

    public bool ResolveAuthoritativeGuestFlag(CanonicalMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        return _recordedGuestByFetchKey.TryGetValue(BuildFetchGuestKey(media), out bool recorded)
            ? recorded
            : media.ResolvedAsGuest;
    }

    public void UpdateCachedThumbnails(string? mediaId, IReadOnlyList<ThumbnailCandidate> probedThumbnails)
    {
        if (string.IsNullOrWhiteSpace(mediaId) || probedThumbnails.Count == 0)
        {
            return;
        }

        foreach (KeyValuePair<string, CanonicalMedia> kv in _sessionCache)
        {
            if (string.Equals(kv.Value.Summary.MediaId, mediaId, StringComparison.Ordinal))
            {
                _sessionCache.TryUpdate(kv.Key, kv.Value with { Thumbnails = probedThumbnails }, kv.Value);
            }
        }
    }

    public async Task<int> StreamPlaylistAsync(
        ParsedUrlTarget target,
        Func<MediaSummary, Task> onEntryDiscovered,
        string? flowId = null,
        CancellationToken ct = default,
        Action<string?, string?>? onPlaylistMeta = null,
        bool bypassCache = false,
        int? maxEntries = null)
    {
        ParsedUrlTarget effectiveTarget = NormalizeEffectivePlaylistTarget(target);
        string cacheScope = maxEntries is null ? string.Empty : $"|first={maxEntries}";
        AppSettings settings = _settings.GetSnapshot();
        AccountPlatformKind cookiePlatform = effectiveTarget.Platform == PlatformKind.Twitter
            ? AccountPlatformKind.X
            : AccountPlatformKind.YouTube;
        ResolvedExecutionAuth authState = await _auth.ResolveExecutionAuthAsync(cookiePlatform, forceGuestMode: null, ct).ConfigureAwait(false);
        string playlistCacheKey = BuildPlaylistCacheKey(effectiveTarget, authState.CacheIdentityKey, settings) + cacheScope;

        if (!bypassCache && _playlistSessionCache.TryGetValue(playlistCacheKey, out CachedPlaylistSnapshot? cachedList))
        {
            return await ReplayCachedPlaylistAsync(cachedList, onEntryDiscovered, onPlaylistMeta, ct).ConfigureAwait(false);
        }

        using IDisposable? activityLease = _activity is not null
            ? await _activity.EnterWorkScopeAsync(ct).ConfigureAwait(false)
            : null;
        using IDisposable slot = await _gatekeeper.AcquireExtractionSlotAsync(ct).ConfigureAwait(false);

        settings = _settings.GetSnapshot();
        authState = await _auth.ResolveExecutionAuthAsync(cookiePlatform, forceGuestMode: null, ct).ConfigureAwait(false);
        playlistCacheKey = BuildPlaylistCacheKey(effectiveTarget, authState.CacheIdentityKey, settings) + cacheScope;
        if (!bypassCache && _playlistSessionCache.TryGetValue(playlistCacheKey, out cachedList))
        {
            return await ReplayCachedPlaylistAsync(cachedList, onEntryDiscovered, onPlaylistMeta, ct).ConfigureAwait(false);
        }

        DiagnosticRuntimeContext diagCtx = BuildDiagnosticContext(authState, settings);

        bool potReady = false;
        if (effectiveTarget.Platform == PlatformKind.Youtube && settings.PotEnabled)
        {
            potReady = await _pot.EnsureStartedAsync(ct: ct).ConfigureAwait(false);
        }

        (CookieRunfileLease? cookieLease, _) = await _auth.LeaseWritableCookieRunfileAsync(
            cookiePlatform,
            ct,
            forceGuest: authState.IsEffectiveGuest,
            boundProfileId: authState.SavedProfile?.ProfileId).ConfigureAwait(false);
        using CookieRunfileLease? leaseToDispose = cookieLease;

        List<MediaSummary> capturedItems = [];
        string? capturedTitle = null;
        string? capturedUploader = null;

        Task CaptureAndForwardAsync(MediaSummary item)
        {
            capturedItems.Add(item);
            return onEntryDiscovered(item);
        }

        void CaptureMeta(string? title, string? uploader)
        {
            capturedTitle ??= title;
            capturedUploader ??= uploader;
            onPlaylistMeta?.Invoke(title, uploader);
        }

        (int count, ProcessRunResult res) = await RunFlatStreamAttemptAsync(
            effectiveTarget,
            settings,
            potReady,
            authState.EffectiveSabrOnly,
            cookieLease?.FilePath,
            skipAuthCheck: false,
            CaptureAndForwardAsync,
            CaptureMeta,
            maxEntries,
            ct).ConfigureAwait(false);

        using CookieRunfileLease? renewedLease = res.ExitCode != 0 && count == 0
            ? await ReplaceDeadLeaseAsync(cookieLease, res.OutputLines, cookiePlatform, ct).ConfigureAwait(false)
            : null;
        if (renewedLease is not null)
        {
            cookieLease = renewedLease;
            (count, res) = await RunFlatStreamAttemptAsync(
                effectiveTarget,
                settings,
                potReady,
                authState.EffectiveSabrOnly,
                cookieLease.FilePath,
                skipAuthCheck: false,
                CaptureAndForwardAsync,
                CaptureMeta,
                maxEntries,
                ct).ConfigureAwait(false);
        }

        if (res.ExitCode == 0 || count > 0)
        {
            if (res.ExitCode == 0 && (!settings.PotEnabled || potReady))
            {
                _playlistSessionCache[playlistCacheKey] = new CachedPlaylistSnapshot(
                    [.. capturedItems],
                    capturedTitle,
                    capturedUploader);
            }

            return count;
        }

        string joined = string.Join('\n', res.OutputLines);

        if (IsMissingOrEmptyChannelTab(effectiveTarget, joined))
        {
            _observability.Log(
                TraceLogLevel.Info,
                "extract.channel_tab_empty",
                $"Channel tab returned no entries for '{effectiveTarget.NormalizedUrl}'.",
                flowId: flowId);
            if (!settings.PotEnabled || potReady)
            {
                _playlistSessionCache[playlistCacheKey] = new CachedPlaylistSnapshot([], null, null);
            }

            return 0;
        }

        // Personalized Mix playlists (RDMM<vid> / RDAMVM<vid>) belong to a specific logged-in user;
        // when guest or another account tries to open them, yt-dlp prints "Unable to recognize playlist"
        // or "This playlist type is unviewable". Fall back cleanly to the public seed Mix RD<vid>.
        if (effectiveTarget.Platform == PlatformKind.Youtube
            && effectiveTarget.ListKind == PlaylistKind.MixRadio
            && (joined.Contains("Unable to recognize playlist", StringComparison.OrdinalIgnoreCase)
                || joined.Contains("This playlist type is unviewable", StringComparison.OrdinalIgnoreCase))
            && (UrlTargetParser.TryExtractMixSeedVideoId(effectiveTarget.ListId, out string seedVid)
                || (!string.IsNullOrWhiteSpace(effectiveTarget.VideoId) && (seedVid = effectiveTarget.VideoId).Length == 11))
            && !string.Equals(effectiveTarget.ListId, $"RD{seedVid}", StringComparison.OrdinalIgnoreCase))
        {
            string fallbackListId = $"RD{seedVid}";
            ParsedUrlTarget fallbackTarget = effectiveTarget with
            {
                ListId = fallbackListId,
                VideoId = seedVid,
                NormalizedUrl = $"https://www.youtube.com/watch?v={seedVid}&list={fallbackListId}&start_radio=1",
            };
            _observability.Log(
                TraceLogLevel.Warning,
                "extract.playlist.mix_fallback",
                $"Personalized Mix '{effectiveTarget.ListId}' unavailable; retrying public Mix '{fallbackListId}'.",
                flowId: flowId);

            capturedItems.Clear();
            capturedTitle = null;
            capturedUploader = null;

            (int mixCount, ProcessRunResult mixRes) = await RunFlatStreamAttemptAsync(
                fallbackTarget,
                settings,
                potReady,
                authState.EffectiveSabrOnly,
                cookieLease?.FilePath,
                skipAuthCheck: false,
                CaptureAndForwardAsync,
                CaptureMeta,
                maxEntries,
                ct).ConfigureAwait(false);

            if (mixRes.ExitCode == 0 || mixCount > 0)
            {
                if (mixRes.ExitCode == 0 && (!settings.PotEnabled || potReady))
                {
                    _playlistSessionCache[playlistCacheKey] = new CachedPlaylistSnapshot(
                        [.. capturedItems],
                        capturedTitle,
                        capturedUploader);
                }

                return mixCount;
            }

            res = mixRes;
            joined = string.Join('\n', mixRes.OutputLines);
        }

        DiagnosisResult diag = _diagnostics.Diagnose(res.ExitCode, joined, phase: "parse", runtimeContext: diagCtx);
        if (diag.Code == "rate_limited_429")
        {
            _gatekeeper.TripRateLimitPause();
        }

        string diagOutput = joined;
        // Issue #92 parity: retry once with youtubetab:skip=authcheck only when authcheck wrapped a missing webpage and NOT a network cause.
        if (joined.Contains("youtubetab:skip=authcheck", StringComparison.OrdinalIgnoreCase) && diag.Category != "network")
        {
            _observability.Log(TraceLogLevel.Warning, "extract", "Retrying playlist extraction with youtubetab:skip=authcheck", flowId: flowId);
            capturedItems.Clear();
            capturedTitle = null;
            capturedUploader = null;

            (int retryCount, ProcessRunResult retryRes) = await RunFlatStreamAttemptAsync(
                effectiveTarget,
                settings,
                potReady,
                authState.EffectiveSabrOnly,
                cookieLease?.FilePath,
                skipAuthCheck: true,
                CaptureAndForwardAsync,
                CaptureMeta,
                maxEntries,
                ct).ConfigureAwait(false);
            if (retryRes.ExitCode == 0 || retryCount > 0)
            {
                if (retryRes.ExitCode == 0 && (!settings.PotEnabled || potReady))
                {
                    _playlistSessionCache[playlistCacheKey] = new CachedPlaylistSnapshot(
                        [.. capturedItems],
                        capturedTitle,
                        capturedUploader);
                }

                return retryCount;
            }

            diagOutput = string.Join('\n', retryRes.OutputLines);
            if (IsMissingOrEmptyChannelTab(effectiveTarget, diagOutput))
            {
                _observability.Log(
                    TraceLogLevel.Info,
                    "extract.channel_tab_empty",
                    $"Channel tab returned no entries for '{effectiveTarget.NormalizedUrl}'.",
                    flowId: flowId);
                if (!settings.PotEnabled || potReady)
                {
                    _playlistSessionCache[playlistCacheKey] = new CachedPlaylistSnapshot([], null, null);
                }

                return 0;
            }

            diag = _diagnostics.Diagnose(retryRes.ExitCode, diagOutput, phase: "parse", runtimeContext: diagCtx);
        }

        _observability.Log(
            diag.Severity == DiagnosticSeverityKind.Recoverable ? TraceLogLevel.Warning : TraceLogLevel.Error,
            "extract.playlist_failed",
            $"[{diag.Code}] {ObservabilityService.ExtractCompactErrorSummary(diagOutput)}",
            flowId: flowId);
        throw new ExtractionException(diag, diag.OverrideTitle ?? diag.Code);
    }

    private static async Task<int> ReplayCachedPlaylistAsync(
        CachedPlaylistSnapshot cached,
        Func<MediaSummary, Task> onEntryDiscovered,
        Action<string?, string?>? onPlaylistMeta,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (cached.PlaylistTitle is not null || cached.PlaylistUploader is not null)
        {
            onPlaylistMeta?.Invoke(cached.PlaylistTitle, cached.PlaylistUploader);
        }

        foreach (MediaSummary item in cached.Items)
        {
            ct.ThrowIfCancellationRequested();
            await onEntryDiscovered(item).ConfigureAwait(false);
        }

        return cached.Items.Count;
    }

    private async Task<CanonicalMedia> ExecuteSingleCoreAsync(
        ParsedUrlTarget target,
        string cacheKey,
        bool? forceGuestMode,
        string? accountProfileId,
        string? flowId,
        CancellationToken ct)
    {
        using IDisposable? activityLease = _activity is not null
            ? await _activity.EnterWorkScopeAsync(ct).ConfigureAwait(false)
            : null;
        using IDisposable slot = await _gatekeeper.AcquireExtractionSlotAsync(ct).ConfigureAwait(false);
        AppSettings settings = _settings.GetSnapshot();
        AccountPlatformKind cookiePlatform = target.Platform == PlatformKind.Twitter
            ? AccountPlatformKind.X
            : AccountPlatformKind.YouTube;
        ResolvedExecutionAuth authState = await _auth.ResolveExecutionAuthAsync(cookiePlatform, forceGuestMode, ct, accountProfileId).ConfigureAwait(false);
        DiagnosticRuntimeContext diagCtx = BuildDiagnosticContext(authState, settings);

        bool potReady = false;
        if (target.Platform == PlatformKind.Youtube && settings.PotEnabled)
        {
            potReady = await _pot.EnsureStartedAsync(ct: ct).ConfigureAwait(false);
        }

        (CookieRunfileLease? cookieLease, _) = await _auth.LeaseWritableCookieRunfileAsync(
            cookiePlatform,
            ct,
            forceGuest: authState.IsEffectiveGuest,
            boundProfileId: authState.SavedProfile?.ProfileId).ConfigureAwait(false);
        using CookieRunfileLease? leaseToDispose = cookieLease;

        bool sabrOnly = authState.EffectiveSabrOnly;
        (CanonicalMedia? media, bool sabrSeen, DiagnosisResult? diag) = await RunSingleExtractAttemptAsync(
            target, settings, potReady, sabrOnly, cookieLease?.FilePath, authState.ScopeKey, authState.IsEffectiveGuest, diagCtx, ct).ConfigureAwait(false);

        // A run that came back signed out may still have media, but only what a visitor sees.
        bool sessionDead = AccountSessionManager.IsSessionDead(cookieLease) || diag?.Code == "cookie_expired";
        using CookieRunfileLease? renewedLease = sessionDead
            ? await ReplaceDeadLeaseAsync(cookieLease, ["cookies are no longer valid"], cookiePlatform, ct).ConfigureAwait(false)
            : null;
        if (renewedLease is not null)
        {
            cookieLease = renewedLease;
            (CanonicalMedia? newMedia, bool newSabrSeen, DiagnosisResult? newDiag) = await RunSingleExtractAttemptAsync(
                target, settings, potReady, sabrOnly, cookieLease.FilePath, authState.ScopeKey, authState.IsEffectiveGuest, diagCtx, ct).ConfigureAwait(false);
            if (newMedia is not null || media is null)
            {
                (media, sabrSeen, diag) = (newMedia, newSabrSeen, newDiag);
                sessionDead = false;
            }
        }

        bool needsSabrRetry = YouTubeSabrModule.ShouldAttemptFallbackRetry(
            target.Platform,
            sabrSeen,
            sabrOnly,
            media,
            EffectiveSabrPolicy);

        if (needsSabrRetry)
        {
            _observability.Log(
                TraceLogLevel.Warning,
                "extract",
                $"Extraction hit SABR restriction (scope='{authState.ScopeKey}'); retrying with web_safari to check for higher formats.",
                flowId: flowId);

            (CanonicalMedia? retriedMedia, _, DiagnosisResult? retryDiag) = await RunSingleExtractAttemptAsync(
                target, settings, potReady, accountSabrOnly: true, cookieLease?.FilePath, authState.ScopeKey, authState.IsEffectiveGuest, diagCtx, ct).ConfigureAwait(false);

            bool retryImproved = YouTubeSabrModule.DidRetryImproveQuality(media, retriedMedia);

            if (retryImproved)
            {
                media = retriedMedia;
                diag = retryDiag;
                if (!authState.IsEffectiveGuest && authState.SavedProfile is not null)
                {
                    await _auth.MarkProfileSabrOnlyAsync(authState.SavedProfile.ProfileId, true, ct).ConfigureAwait(false);
                }
                else
                {
                    _auth.SetGuestSessionSabrOnly(true);
                }
            }
        }

        if (media is null)
        {
            if (sessionDead && diag is not null)
            {
                // yt-dlp ends with "sign in to confirm you're not a bot"; the cause is the dead session.
                diag = _diagnostics.DiagnoseDeadSession(diag, diagCtx);
            }

            DiagnosisResult finalDiag = diag ?? _diagnostics.Diagnose(1, "Extraction failed without JSON payload", phase: "parse", runtimeContext: diagCtx);
            if (finalDiag.Code == "rate_limited_429")
            {
                _gatekeeper.TripRateLimitPause();
            }

            _observability.Log(
                finalDiag.Severity == DiagnosticSeverityKind.Recoverable ? TraceLogLevel.Warning : TraceLogLevel.Error,
                "extract.failed",
                $"[{finalDiag.Code}] {finalDiag.OverrideMessage ?? finalDiag.OverrideTitle ?? ObservabilityService.ExtractCompactErrorSummary(finalDiag.RawTail)}");
            throw new ExtractionException(finalDiag, finalDiag.OverrideTitle ?? finalDiag.Code);
        }

        if ((!settings.PotEnabled || potReady) && !sessionDead)
        {
            _sessionCache[cacheKey] = media;
            ResolvedExecutionAuth updatedAuth = await _auth.ResolveExecutionAuthAsync(cookiePlatform, forceGuestMode, ct, authState.SavedProfile?.ProfileId).ConfigureAwait(false);
            string postCacheKey = BuildSingleCacheKey(target, updatedAuth.CacheIdentityKey, settings);
            _sessionCache[postCacheKey] = media;
        }

        return media;
    }

    /// <summary>A lease with newer cookies when yt-dlp found the session dead and it could be renewed, else null.</summary>
    private async Task<CookieRunfileLease?> ReplaceDeadLeaseAsync(
        CookieRunfileLease? lease,
        IReadOnlyList<string> output,
        AccountPlatformKind platform,
        CancellationToken ct)
    {
        if (Sessions is null || lease is null || !AccountSessionManager.IsSessionDead(lease, output))
        {
            return null;
        }

        lease.Dispose();
        return await Sessions.RecoverAsync(lease, ct).ConfigureAwait(false)
            ? (await _auth.LeaseWritableCookieRunfileAsync(platform, ct, boundProfileId: lease.ProfileId).ConfigureAwait(false)).Lease
            : null;
    }

    private static DiagnosticRuntimeContext BuildDiagnosticContext(ResolvedExecutionAuth authState, AppSettings settings) =>
        new(
            IsEffectiveGuest: authState.IsEffectiveGuest,
            IsTemporaryGuestMode: authState.IsTemporaryGuestMode,
            HasSavedAccount: authState.SavedProfile is not null,
            HasEffectiveProxy: EffectiveProxyDetector.HasEffectiveProxy(settings));

    private async Task<(CanonicalMedia? Media, bool SabrSeen, DiagnosisResult? Diagnosis)> RunSingleExtractAttemptAsync(
        ParsedUrlTarget target,
        AppSettings settings,
        bool potReady,
        bool accountSabrOnly,
        string? cookieRunfilePath,
        string accountScopeKey,
        bool resolvedAsGuest,
        DiagnosticRuntimeContext diagCtx,
        CancellationToken ct)
    {
        IReadOnlyList<string> args = BuildDiscoveryArguments(
            target,
            settings,
            _paths,
            _toolchain,
            _pot.BaseUrl,
            potReady,
            accountSabrOnly,
            cookieRunfilePath,
            isPlaylistFlat: false,
            skipPlaylistAuthCheck: false,
            potServerVersion: _pot.RunningVersion,
            sabrPolicy: EffectiveSabrPolicy);

        _observability.Log(TraceLogLevel.Debug, "extract.cli", CustomArgsSanitizer.FormatRedactedCommandPreview("yt-dlp.exe", args));
        ProcessRunResult res = ProcessRunnerOverride is not null
            ? await ProcessRunnerOverride(_toolchain.GetYtDlpPath(), args, _paths.TempDir, _paths, null, ct).ConfigureAwait(false)
            : await ManagedProcessRunner.RunStreamingAsync(
                _toolchain.GetYtDlpPath(),
                args,
                _paths.TempDir,
                _paths,
                ct: ct).ConfigureAwait(false);

        if (res.Cancelled || ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            throw new OperationCanceledException();
        }

        string fullOutput = string.Join('\n', res.OutputLines);
        bool sabrSeen = YouTubeSabrModule.DetectSabrForceWarning(fullOutput, EffectiveSabrPolicy);

        if (res.ExitCode == 0)
        {
            foreach (string line in res.OutputLines.Reverse())
            {
                string candidate = YouTubeSabrModule.StripOutputLinePrefix(line, EffectiveSabrPolicy).Trim();
                if (!candidate.StartsWith('{'))
                {
                    continue;
                }

                try
                {
                    using JsonDocument doc = JsonDocument.Parse(candidate);
                    CanonicalMedia mapped = CanonicalMediaMapper.MapCanonicalMedia(
                        doc.RootElement,
                        accountScopeKey,
                        DateTimeOffset.UtcNow,
                        target.Platform,
                        sabrSeen,
                        resolvedAsGuest);
                    _recordedGuestByFetchKey[BuildFetchGuestKey(mapped)] = resolvedAsGuest;
                    return (mapped, sabrSeen, null);
                }
                catch
                {
                    // Continue scanning lines in case multiple lines look JSON-like.
                }
            }
        }

        DiagnosisResult diag = _diagnostics.Diagnose(res.ExitCode, fullOutput, phase: "parse", runtimeContext: diagCtx);
        _observability.Log(
            TraceLogLevel.Warning,
            "extract.attempt_failed",
            $"[exit={res.ExitCode}][{diag.Code}] {ObservabilityService.ExtractCompactErrorSummary(fullOutput)}");
        return (null, sabrSeen || diag.Code == "sabr_formats_skipped", diag);
    }

    private async Task<(int Count, ProcessRunResult Result)> RunFlatStreamAttemptAsync(
        ParsedUrlTarget target,
        AppSettings settings,
        bool potReady,
        bool accountSabrOnly,
        string? cookieRunfilePath,
        bool skipAuthCheck,
        Func<MediaSummary, Task> onEntry,
        Action<string?, string?>? onPlaylistMeta,
        int? maxEntries,
        CancellationToken ct)
    {
        IReadOnlyList<string> args = BuildDiscoveryArguments(
            target,
            settings,
            _paths,
            _toolchain,
            _pot.BaseUrl,
            potReady,
            accountSabrOnly,
            cookieRunfilePath,
            isPlaylistFlat: true,
            skipPlaylistAuthCheck: skipAuthCheck,
            playlistMaxItems: maxEntries,
            potServerVersion: _pot.RunningVersion,
            sabrPolicy: EffectiveSabrPolicy);

        int count = 0;
        bool sawUnrecognizedPlaylistWarning = false;
        MediaSummary? pendingFirst = null;
        string? pendingMetaTitle = null;
        string? pendingMetaUploader = null;
        bool metaReported = false;
        object streamGate = new();

        ProcessRunResult res = ProcessRunnerOverride is not null
            ? await ProcessRunnerOverride(_toolchain.GetYtDlpPath(), args, _paths.TempDir, _paths, HandleLine, ct).ConfigureAwait(false)
            : await ManagedProcessRunner.RunStreamingAsync(
                _toolchain.GetYtDlpPath(),
                args,
                _paths.TempDir,
                _paths,
                onLineReceived: HandleLine,
                ct: ct).ConfigureAwait(false);

        if (res.Cancelled || ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            throw new OperationCanceledException();
        }

        void HandleLine(string line)
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (line.Contains("Unable to recognize playlist", StringComparison.OrdinalIgnoreCase)
                || line.Contains("This playlist type is unviewable", StringComparison.OrdinalIgnoreCase))
            {
                sawUnrecognizedPlaylistWarning = true;
            }

            string trimmed = YouTubeSabrModule.StripOutputLinePrefix(line, EffectiveSabrPolicy).Trim();
            if (!trimmed.StartsWith('{'))
            {
                return;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(trimmed);
                MediaSummary? flushFirst = null;
                string? emitTitle = null;
                string? emitUploader = null;
                bool shouldEmitCurrent = false;
                int idx;

                lock (streamGate)
                {
                    idx = ++count;
                    MediaSummary summary = CanonicalMediaMapper.MapSummary(doc.RootElement, target.Platform, idx);

                    if (!metaReported)
                    {
                        string? plTitle = GetOptionalJsonString(doc.RootElement, "playlist_title")
                            ?? GetOptionalJsonString(doc.RootElement, "playlist");
                        string? plUploader = GetOptionalJsonString(doc.RootElement, "playlist_uploader")
                            ?? GetOptionalJsonString(doc.RootElement, "playlist_channel");
                        if (!string.IsNullOrWhiteSpace(plTitle)
                            && string.Equals(plTitle, target.ListId, StringComparison.OrdinalIgnoreCase))
                        {
                            plTitle = null;
                        }

                        if (!string.IsNullOrWhiteSpace(plTitle) || !string.IsNullOrWhiteSpace(plUploader))
                        {
                            pendingMetaTitle = plTitle;
                            pendingMetaUploader = plUploader;
                        }
                    }

                    if (idx == 1)
                    {
                        pendingFirst = summary;
                    }
                    else
                    {
                        if (pendingFirst is not null)
                        {
                            flushFirst = pendingFirst;
                            pendingFirst = null;
                        }

                        if (!metaReported && (!string.IsNullOrWhiteSpace(pendingMetaTitle) || !string.IsNullOrWhiteSpace(pendingMetaUploader)))
                        {
                            metaReported = true;
                            emitTitle = pendingMetaTitle;
                            emitUploader = pendingMetaUploader;
                        }

                        shouldEmitCurrent = true;
                    }

                    if (shouldEmitCurrent)
                    {
                        if (emitTitle is not null || emitUploader is not null)
                        {
                            onPlaylistMeta?.Invoke(emitTitle, emitUploader);
                        }

                        if (flushFirst is not null)
                        {
                            onEntry(flushFirst).GetAwaiter().GetResult();
                        }

                        onEntry(summary).GetAwaiter().GetResult();
                    }
                }
            }
            catch
            {
                // Ignore malformed line while streaming.
            }
        }

        if (pendingFirst is not null)
        {
            if (sawUnrecognizedPlaylistWarning)
            {
                return (0, res with { ExitCode = res.ExitCode == 0 ? 1 : res.ExitCode });
            }

            if (!metaReported && (!string.IsNullOrWhiteSpace(pendingMetaTitle) || !string.IsNullOrWhiteSpace(pendingMetaUploader)))
            {
                onPlaylistMeta?.Invoke(pendingMetaTitle, pendingMetaUploader);
            }

            await onEntry(pendingFirst).ConfigureAwait(false);
        }

        if (sawUnrecognizedPlaylistWarning && count == 0 && res.ExitCode == 0)
        {
            return (0, res with { ExitCode = 1 });
        }

        return (count, res);
    }

    private static string? GetOptionalJsonString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()?.Trim()
            : null;

    private static string NormalizeCliProxy(string raw, string defaultScheme)
    {
        string trimmed = raw.Trim();
        return trimmed.Contains("://", StringComparison.Ordinal)
            ? trimmed
            : $"{defaultScheme}://{trimmed}";
    }
}
