using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Sabr;
using FluentYTDL.Core.Settings;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace FluentYTDL.Core.Toolchain;

internal sealed record DenoValidationResult(
    bool Exists,
    bool Compatible,
    string? Version,
    string StatusCode,
    string Detail);

internal sealed class PotRuntimeHooks
{
    public Func<CancellationToken, Task<DenoValidationResult>>? ValidateDenoAsync { get; init; }
    public Func<string, string, string, CancellationToken, Task>? InstallDependenciesAsync { get; init; }
    public Func<string, string, string, string, string, CancellationToken, Task>? RunOfflinePreAcceptanceAsync { get; init; }
    public Func<string, string, CancellationToken, Task>? RunYtDlpPluginProbeAsync { get; init; }
    public Action<int>? OnAfterTargetReplaced { get; init; }
    public bool SimulateHardProcessCrashWithoutInProcessRollback { get; init; }
}

/// <summary>
/// Discovers, probes, caches GitHub release checks (24h ETag + rate-limit cooldown), enforces Deno [2.9.7, 3.0.0)
/// bounds, validates lockstep POT server+plugin bundles, and executes idle-gated 3-item atomic POT transactions.
/// </summary>
public sealed partial class ToolchainManager
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions CacheJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private const long MaxPotPluginAssetBytes = 16 * 1024 * 1024;
    public const int FfmpegFreshnessWindowDays = 30;

    private readonly AppPaths _paths;
    private readonly HttpClient? _injectedHttp;
    private readonly SettingsService? _settings;
    private readonly ObservabilityService? _observability;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private readonly ConcurrentDictionary<ExternalToolKind, string> _pendingToolVersions = new();

    private PotSupervisor? _potSupervisor;
    private ComponentActivityCoordinator? _activityCoordinator;
    private Func<Task>? _onDeferredCommitCompleted;

    public event Action<ToolDownloadProgressPayload>? DownloadProgressChanged;

    public ToolchainManager(
        AppPaths paths,
        HttpClient? httpClient = null,
        SettingsService? settings = null,
        ObservabilityService? observability = null,
        YouTubeSabrPolicy? sabrPolicy = null)
    {
        _paths = paths;
        _injectedHttp = httpClient;
        _settings = settings;
        _observability = observability;
        SabrPolicy = sabrPolicy ?? YouTubeSabrPolicy.ExperimentalDefault;
    }

    internal PotRuntimeHooks? Hooks { get; set; }

    public Func<string, IReadOnlyList<string>, string, CancellationToken, Task<ProcessRunResult>>? ProcessRunnerOverride { get; init; }

    public YouTubeSabrPolicy SabrPolicy { get; init; } = YouTubeSabrPolicy.ExperimentalDefault;

    public bool AllowLoopbackDownloadsForTesting { get; init; }

    public TimeSpan DownloadStallTimeout { get; init; } = ComponentHttpDownloader.DefaultStallTimeout;

    public string GitHubApiBaseUrl { get; init; } = "https://api.github.com";

    public string MirrorBaseUrl { get; init; } = "https://fluentytdl.sakuraforgot.com/v1";

    public string GitHubDownloadBaseUrl { get; init; } = "https://github.com";

    internal Task? PendingActivationTask { get; private set; }

    public string? PendingPotVersion { get; private set; }

    public string GetYtDlpPath() => Path.Combine(_paths.ToolsRoot, "yt-dlp", "yt-dlp.exe");
    public string GetFfmpegPath() => Path.Combine(_paths.ToolsRoot, "ffmpeg", "ffmpeg.exe");
    public string GetFfprobePath() => Path.Combine(_paths.ToolsRoot, "ffmpeg", "ffprobe.exe");
    public string GetDenoPath() => Path.Combine(_paths.ToolsRoot, "deno", "deno.exe");
    public string GetAtomicParsleyPath() => Path.Combine(_paths.ToolsRoot, "atomicparsley", "AtomicParsley.exe");
    public string GetPotRootDir() => Path.Combine(_paths.ToolsRoot, "pot-provider");
    public string GetPotServerDir() => Path.Combine(GetPotRootDir(), "server");
    public string GetPotPluginDir() => Path.Combine(_paths.ToolsRoot, "yt-dlp", "yt-dlp-plugins");
    public string GetPotPluginPath() => Path.Combine(GetPotPluginDir(), PotBundleManager.PluginArchiveFileName);

    public void AttachPotRuntime(
        PotSupervisor potSupervisor,
        ComponentActivityCoordinator activityCoordinator,
        Func<Task>? onDeferredCommitCompleted = null)
    {
        _potSupervisor = potSupervisor;
        _activityCoordinator = activityCoordinator;
        _onDeferredCommitCompleted = onDeferredCommitCompleted;
    }

    public static (string Owner, string Repo) ResolveYtDlpRepository(
        YtDlpChannelKind channel,
        YouTubeSabrPolicy? sabrPolicy = null) =>
        YouTubeSabrModule.ResolveYtDlpRepository(channel, sabrPolicy);

    /// <summary>
    /// Single source of truth used by both <c>ExtractionCoordinator</c> and <c>DownloadCommandBuilder</c>
    /// before injecting <c>--plugin-dirs</c> and <c>youtubepot-bgutilhttp:base_url=...</c>.
    /// </summary>
    public bool IsPotUsable(string? liveServerVersion = null)
    {
        RecoverIncompleteInstallJournal();
        PotBundleInspection inspection = InspectPotBundleInternal(verifyManifestHashes: false, liveServerVersion: liveServerVersion);
        return inspection.Compatible;
    }

    internal async Task<DenoValidationResult> ValidateDenoForPotAsync(CancellationToken ct = default)
    {
        if (Hooks?.ValidateDenoAsync is not null)
        {
            return await Hooks.ValidateDenoAsync(ct).ConfigureAwait(false);
        }

        string denoPath = GetDenoPath();
        if (!File.Exists(denoPath))
        {
            return new DenoValidationResult(false, false, null, ContractCodeCatalog.IpcErrors.PotRuntimeMissing, "Missing deno.exe");
        }

        ToolStatusRecord probe = await ProbeBinaryAsync(ExternalToolKind.Deno, denoPath, ["--version"], ct).ConfigureAwait(false);
        if (!probe.Compatible || string.IsNullOrWhiteSpace(probe.Version))
        {
            return new DenoValidationResult(true, false, probe.Version, ContractCodeCatalog.IpcErrors.PotRuntimeInvalid, probe.Note ?? "Deno failed probe");
        }

        if (!PotBundleManager.IsDenoVersionInPotRange(probe.Version))
        {
            return new DenoValidationResult(
                true,
                false,
                probe.Version,
                ContractCodeCatalog.IpcErrors.PotRuntimeIncompatible,
                $"Deno {probe.Version} outside required [{PotBundleManager.MinimumDenoVersion}, {PotBundleManager.MaximumExclusiveDenoVersion})");
        }

        return new DenoValidationResult(
            true,
            true,
            probe.Version,
            "pot_healthy",
            $"{AppPaths.StripExtendedLengthPrefix(denoPath)} (v{probe.Version})");
    }

    internal async Task RunYtDlpPluginProbeAsync(string ytDlpExe, string baseUrl, CancellationToken ct)
    {
        if (Hooks?.RunYtDlpPluginProbeAsync is not null)
        {
            await Hooks.RunYtDlpPluginProbeAsync(ytDlpExe, baseUrl, ct).ConfigureAwait(false);
            return;
        }

        await PotBundleManager.RunYtDlpPluginProbeAsync(ytDlpExe, GetPotPluginDir(), baseUrl, _paths, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ToolStatusRecord>> InspectAllToolsAsync(CancellationToken ct = default)
    {
        RecoverIncompleteInstallJournal();

        Task<ToolStatusRecord> ytdlp = ProbeBinaryAsync(ExternalToolKind.YtDlp, GetYtDlpPath(), ["--version"], ct);
        Task<ToolStatusRecord> ffmpeg = ProbeBinaryAsync(ExternalToolKind.Ffmpeg, GetFfmpegPath(), ["-version"], ct);
        Task<ToolStatusRecord> ffprobe = ProbeBinaryAsync(ExternalToolKind.Ffprobe, GetFfprobePath(), ["-version"], ct);
        Task<ToolStatusRecord> denoTask = ProbeBinaryAsync(ExternalToolKind.Deno, GetDenoPath(), ["--version"], ct);
        Task<ToolStatusRecord> atomic = ProbeBinaryAsync(ExternalToolKind.AtomicParsley, GetAtomicParsleyPath(), ["--version"], ct);

        ToolStatusRecord deno = await denoTask.ConfigureAwait(false);
        if (deno.Exists && deno.Compatible && !PotBundleManager.IsDenoVersionInPotRange(deno.Version))
        {
            deno = deno with
            {
                Compatible = false,
                StatusCode = "deno_release_incompatible",
                Note = $"Deno {deno.Version} outside [{PotBundleManager.MinimumDenoVersion}, {PotBundleManager.MaximumExclusiveDenoVersion})",
            };
        }

        ToolStatusRecord ffmpegStatus = await ffmpeg.ConfigureAwait(false);
        ToolStatusRecord ffprobeStatus = await ffprobe.ConfigureAwait(false);
        ffmpegStatus = ApplyFfmpegHealthStatus(ffmpegStatus, ffprobeStatus);

        ToolStatusRecord pot = InspectPotBundle();

        return
        [
            await ytdlp.ConfigureAwait(false),
            ffmpegStatus,
            ffprobeStatus,
            deno,
            await atomic.ConfigureAwait(false),
            pot,
        ];
    }

    private ToolStatusRecord ApplyFfmpegHealthStatus(ToolStatusRecord ffmpegStatus, ToolStatusRecord ffprobeStatus)
    {
        if (!string.IsNullOrWhiteSpace(ffmpegStatus.PendingVersion)
            || string.Equals(ffmpegStatus.StatusCode, "tool_pending_apply", StringComparison.Ordinal))
        {
            return ffmpegStatus;
        }

        if (ffmpegStatus.Exists && ffmpegStatus.Compatible && (!ffprobeStatus.Exists || !ffprobeStatus.Compatible))
        {
            return ffmpegStatus with
            {
                Compatible = false,
                StatusCode = "ffmpeg_ffprobe_missing",
                Note = "ffprobe.exe is missing or incompatible.",
            };
        }

        if (ffmpegStatus.Exists
            && ffmpegStatus.Compatible
            && ffprobeStatus.Exists
            && ffprobeStatus.Compatible
            && !TryParseYtDlpFfmpegBuildDate(ffmpegStatus.Version, out _))
        {
            return ffmpegStatus with { StatusCode = "ffmpeg_third_party_build" };
        }

        return ffmpegStatus;
    }

    public Task<ToolReleaseCheckResult> CheckYtDlpUpdateAsync(
        YtDlpChannelKind channel,
        bool forceRefresh = false,
        CancellationToken ct = default) =>
        CheckToolUpdateAsync(ExternalToolKind.YtDlp, channel, forceRefresh, ct);

    public async Task<ToolReleaseCheckResult> CheckToolUpdateAsync(
        ExternalToolKind kind,
        YtDlpChannelKind channel = YtDlpChannelKind.Sabr,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        (string owner, string repo, string channelKey, string cacheKey) = ResolveReleaseTarget(kind, channel, SabrPolicy);
        (string? currentVer, bool ffprobeHealthy, string? localExeSha) = await ProbeToolStateForCheckAsync(kind, ct).ConfigureAwait(false);
        ReleaseCacheStore cache = LoadReleaseCache();

        if (!forceRefresh
            && cache.Entries.TryGetValue(cacheKey, out CachedReleaseEntry? cached)
            && cached.CheckedAtUtc > DateTimeOffset.UtcNow.AddHours(-24))
        {
            return BuildToolReleaseResult(
                kind,
                channelKey,
                currentVer,
                cached.LatestTag,
                cached.AssetDownloadUrl,
                cached.HtmlUrl,
                cached.ExpectedSha256,
                rateLimited: false,
                rateLimitResetSeconds: null,
                fromCache: true,
                cached.CheckedAtUtc,
                ffprobeHealthy,
                localExeSha);
        }

        bool isSabrChannel = kind == ExternalToolKind.YtDlp
            && channel == YtDlpChannelKind.Sabr
            && SabrPolicy.Enabled
            && SabrPolicy.UseForkRepositoryForSabrChannel;

        if (isSabrChannel)
        {
            return await CheckYtDlpSabrReleaseAsync(
                owner,
                repo,
                channelKey,
                cacheKey,
                currentVer,
                localExeSha,
                cache,
                ct).ConfigureAwait(false);
        }

        string apiUrl = $"{GitHubApiBaseUrl.TrimEnd('/')}/repos/{owner}/{repo}/releases/latest";
        cache.Entries.TryGetValue(cacheKey, out CachedReleaseEntry? prev);

        _observability?.Log(TraceLogLevel.Info, "toolchain.check", $"Checking {kind} release at {apiUrl}");

        HttpClient http = AcquireHttpClient(TimeSpan.FromSeconds(20), out bool ownsClient);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            if (prev is not null && !string.IsNullOrWhiteSpace(prev.ETag))
            {
                req.Headers.IfNoneMatch.ParseAdd(prev.ETag);
            }

            bool rateLimited = false;
            int? rateLimitResetSec = null;
            Exception? upstreamFailure = null;

            try
            {
                using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotModified && prev is not null)
                {
                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    cache.Entries[cacheKey] = prev with { CheckedAtUtc = now };
                    SaveReleaseCache(cache);
                    return BuildToolReleaseResult(
                        kind,
                        channelKey,
                        currentVer,
                        prev.LatestTag,
                        prev.AssetDownloadUrl,
                        prev.HtmlUrl,
                        prev.ExpectedSha256,
                        rateLimited: false,
                        rateLimitResetSeconds: null,
                        fromCache: true,
                        now,
                        ffprobeHealthy,
                        localExeSha);
                }

                if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                {
                    rateLimited = true;
                    rateLimitResetSec = TryParseRateLimitResetSeconds(resp.Headers);
                }
                else if ((int)resp.StatusCode >= 500)
                {
                    upstreamFailure = new HttpRequestException($"GitHub API returned {(int)resp.StatusCode}.", null, resp.StatusCode);
                }
                else
                {
                    resp.EnsureSuccessStatusCode();
                    using JsonDocument doc = await JsonDocument.ParseAsync(
                        await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                        cancellationToken: ct).ConfigureAwait(false);

                    JsonElement root = doc.RootElement;
                    string? rawTag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : null;
                    string? releaseName = root.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;
                    string? htmlUrl = root.TryGetProperty("html_url", out JsonElement htmlEl) ? htmlEl.GetString() : null;

                    string? latestVersion;
                    string? dlUrl;
                    string? expectedSha = null;

                    if (kind == ExternalToolKind.PotProvider)
                    {
                        (latestVersion, rawTag, dlUrl, expectedSha) = ParsePotReleaseResponse(root, rawTag);
                    }
                    else
                    {
                        latestVersion = NormalizeRemoteVersion(kind, rawTag, releaseName);
                        dlUrl = FindMatchingAssetUrl(kind, root, out expectedSha, out string? checksumAssetUrl, out string? matchedAssetName);
                        if (string.IsNullOrWhiteSpace(expectedSha) && !string.IsNullOrWhiteSpace(checksumAssetUrl))
                        {
                            expectedSha = await TryFetchAssetSha256FromChecksumFileAsync(http, kind, checksumAssetUrl, matchedAssetName, ct).ConfigureAwait(false);
                        }
                    }

                    string? etag = resp.Headers.ETag?.ToString();
                    DateTimeOffset checkedAt = DateTimeOffset.UtcNow;
                    cache.Entries[cacheKey] = new CachedReleaseEntry(latestVersion, dlUrl, htmlUrl, etag, checkedAt, rawTag, expectedSha);
                    SaveReleaseCache(cache);

                    _observability?.Log(
                        TraceLogLevel.Info,
                        "toolchain.check",
                        $"{kind} remote={latestVersion ?? "none"}, current={currentVer ?? "none"}, url={!string.IsNullOrWhiteSpace(dlUrl)}, sha={!string.IsNullOrWhiteSpace(expectedSha)}");

                    return BuildToolReleaseResult(
                        kind,
                        channelKey,
                        currentVer,
                        latestVersion,
                        dlUrl,
                        htmlUrl,
                        expectedSha,
                        rateLimited: false,
                        rateLimitResetSeconds: null,
                        fromCache: false,
                        checkedAt,
                        ffprobeHealthy,
                        localExeSha);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                upstreamFailure = ex;
            }

            // Mirror failover ONLY for standard stable/nightly/master components (NEVER sabr or pot_provider).
            string? mirrorUrl = TryGetMirrorMetadataUrl(kind, channel);
            if (!string.IsNullOrWhiteSpace(mirrorUrl))
            {
                _observability?.Log(
                    TraceLogLevel.Warning,
                    "toolchain.check",
                    $"GitHub check failed for {kind} (rateLimited={rateLimited}); failing over to metadata mirror.");
                ToolReleaseCheckResult? mirrorResult = await TryCheckViaMirrorAsync(
                    http,
                    kind,
                    channelKey,
                    owner,
                    repo,
                    cacheKey,
                    mirrorUrl,
                    currentVer,
                    ffprobeHealthy,
                    localExeSha,
                    cache,
                    ct).ConfigureAwait(false);
                if (mirrorResult is not null)
                {
                    return mirrorResult;
                }
            }

            if (rateLimited)
            {
                return BuildToolReleaseResult(
                    kind,
                    channelKey,
                    currentVer,
                    prev?.LatestTag,
                    prev?.AssetDownloadUrl,
                    prev?.HtmlUrl,
                    prev?.ExpectedSha256,
                    rateLimited: true,
                    rateLimitResetSeconds: rateLimitResetSec,
                    fromCache: prev is not null,
                    DateTimeOffset.UtcNow,
                    ffprobeHealthy,
                    localExeSha);
            }

            if (upstreamFailure is not null)
            {
                throw upstreamFailure;
            }

            throw new InvalidOperationException($"Failed to check release metadata for {kind} ({channelKey}).");
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    public Task<ToolStatusRecord> DownloadAndApplyYtDlpUpdateAsync(
        YtDlpChannelKind channel,
        string? explicitDownloadUrl = null,
        CancellationToken ct = default) =>
        DownloadAndApplyToolUpdateAsync(ExternalToolKind.YtDlp, channel, explicitDownloadUrl, explicitExpectedSha256: null, ct);

    public async Task<ToolStatusRecord> DownloadAndApplyToolUpdateAsync(
        ExternalToolKind kind,
        YtDlpChannelKind channel = YtDlpChannelKind.Sabr,
        string? explicitDownloadUrl = null,
        string? explicitExpectedSha256 = null,
        CancellationToken ct = default)
    {
        if (kind == ExternalToolKind.PotProvider)
        {
            return await DownloadAndApplyPotUpdateAsync(explicitDownloadUrl, ct).ConfigureAwait(false);
        }

        (_, _, string channelKey, string cacheKey) = ResolveReleaseTarget(kind, channel, SabrPolicy);
        string? dlUrl = explicitDownloadUrl;
        string? expectedSha = NormalizeSha256OrNull(explicitExpectedSha256);

        if (string.IsNullOrWhiteSpace(dlUrl))
        {
            ToolReleaseCheckResult check = await CheckToolUpdateAsync(kind, channel, forceRefresh: true, ct).ConfigureAwait(false);
            if (check.LatestIncompatible)
            {
                throw new ToolchainException(
                    ContractCodeCatalog.IpcErrors.PotRuntimeIncompatible,
                    $"Latest {kind} release '{check.LatestVersion}' is outside compatible range.");
            }

            dlUrl = check.DownloadUrl;
            expectedSha ??= NormalizeSha256OrNull(check.ExpectedSha256);
        }
        else if (string.IsNullOrWhiteSpace(expectedSha))
        {
            ReleaseCacheStore cache = LoadReleaseCache();
            if (cache.Entries.TryGetValue(cacheKey, out CachedReleaseEntry? cachedEntry)
                && string.Equals(cachedEntry.AssetDownloadUrl, dlUrl, StringComparison.Ordinal))
            {
                expectedSha = NormalizeSha256OrNull(cachedEntry.ExpectedSha256);
            }
        }

        if (string.IsNullOrWhiteSpace(dlUrl))
        {
            throw new InvalidOperationException($"No downloadable asset URL resolved for '{kind}' ({channel}).");
        }

        Uri uri = new(dlUrl);
        string ext = Path.GetExtension(uri.AbsolutePath);
        if (string.IsNullOrWhiteSpace(ext))
        {
            ext = kind == ExternalToolKind.YtDlp ? ".exe" : ".zip";
        }

        _paths.EnsureCreated();
        string stageFile = Path.Combine(_paths.TempDir, $"dl_{kind.ToString().ToLowerInvariant()}_{Guid.NewGuid():N}{ext}");
        try
        {
            await CreateDownloader().DownloadFileAsync(kind, uri, stageFile, EmitDownloadProgress, ct).ConfigureAwait(false);
            return await InstallToolInternalAsync(
                kind,
                stageFile,
                expectedSha,
                manifestChannel: kind == ExternalToolKind.YtDlp ? channelKey : "stable",
                ct).ConfigureAwait(false);
        }
        finally
        {
            DeleteFileQuietly(stageFile);
        }
    }

    /// <summary>
    /// Installs or replaces a local binary package (<c>.exe</c>/<c>.zip</c>/<c>.7z</c>) or POT package
    /// (full offline bundle, upstream source zip, or matching-version plugin zip) atomically.
    /// </summary>
    public Task<ToolStatusRecord> ImportLocalToolAsync(
        ExternalToolKind kind,
        string sourcePackagePath,
        string? expectedSha256 = null,
        CancellationToken ct = default) =>
        InstallToolInternalAsync(kind, sourcePackagePath, expectedSha256, manifestChannel: "local", ct);

    private async Task<ToolStatusRecord> InstallToolInternalAsync(
        ExternalToolKind kind,
        string sourcePackagePath,
        string? expectedSha256,
        string manifestChannel,
        CancellationToken ct)
    {
        if (!File.Exists(sourcePackagePath))
        {
            throw new FileNotFoundException("Tool source package not found.", sourcePackagePath);
        }

        string? normalizedExpected = NormalizeSha256OrNull(expectedSha256);
        if (!string.IsNullOrWhiteSpace(expectedSha256) && string.IsNullOrWhiteSpace(normalizedExpected))
        {
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotHashMismatch,
                $"Invalid expected SHA-256 format: '{expectedSha256}'.");
        }

        EmitDownloadProgress(new ToolDownloadProgressPayload(kind, "verifying", 0, null, null, null));
        string actualPackageSha = await ComputeFileSha256HexAsync(sourcePackagePath, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(normalizedExpected)
            && !string.Equals(actualPackageSha, normalizedExpected, StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotHashMismatch,
                $"SHA-256 verification failed: expected {normalizedExpected}, got {actualPackageSha}");
        }

        if (kind == ExternalToolKind.PotProvider)
        {
            return await ImportLocalPotPackageAsync(sourcePackagePath, ct).ConfigureAwait(false);
        }

        await _updateLock.WaitAsync(ct).ConfigureAwait(false);
        string stagingDir = Path.Combine(_paths.TempDir, $"tool_stage_{Guid.NewGuid():N}");
        string targetDir = GetToolDirectory(kind);
        bool transferredOwnership = false;

        try
        {
            Directory.CreateDirectory(stagingDir);
            Directory.CreateDirectory(targetDir);

            string ext = Path.GetExtension(sourcePackagePath).ToLowerInvariant();
            string primaryName = GetExpectedExecutableName(kind);
            ToolStatusRecord stagedProbe;
            List<(string SourcePath, string DestPath)> stagedMoves = [];

            if (ext == ".exe")
            {
                ValidatePeHeader(sourcePackagePath);
                string stagedExe = Path.Combine(stagingDir, primaryName);
                File.Copy(sourcePackagePath, stagedExe, overwrite: true);

                stagedProbe = await ProbeBinaryAsync(kind, stagedExe, [GetVersionFlag(kind)], ct).ConfigureAwait(false);
                if (!stagedProbe.Compatible)
                {
                    throw new InvalidOperationException($"Imported executable failed version probe: {stagedProbe.Note}");
                }

                ValidateDenoCompatibilityIfNeeded(kind, stagedProbe.Version);
                stagedMoves.Add((stagedExe, Path.Combine(targetDir, primaryName)));
            }
            else if (ext is ".zip" or ".7z")
            {
                EmitDownloadProgress(new ToolDownloadProgressPayload(kind, "extracting", 0, null, null, null));
                ExtractArchiveSafely(sourcePackagePath, stagingDir);
                string? locatedExe = Directory.EnumerateFiles(stagingDir, primaryName, SearchOption.AllDirectories).FirstOrDefault();
                if (locatedExe is null)
                {
                    throw new InvalidDataException($"Archive does not contain expected entry '{primaryName}'.");
                }

                ValidatePeHeader(locatedExe);
                stagedProbe = await ProbeBinaryAsync(kind, locatedExe, [GetVersionFlag(kind)], ct).ConfigureAwait(false);
                if (!stagedProbe.Compatible)
                {
                    throw new InvalidOperationException($"Extracted executable failed version probe: {stagedProbe.Note}");
                }

                ValidateDenoCompatibilityIfNeeded(kind, stagedProbe.Version);
                stagedMoves.Add((locatedExe, Path.Combine(targetDir, primaryName)));

                string? ffprobeSrc = kind == ExternalToolKind.Ffmpeg
                    ? Directory.EnumerateFiles(stagingDir, "ffprobe.exe", SearchOption.AllDirectories).FirstOrDefault()
                    : null;
                if (ffprobeSrc is not null)
                {
                    ValidatePeHeader(ffprobeSrc);
                    ToolStatusRecord ffprobeProbe = await ProbeBinaryAsync(
                        ExternalToolKind.Ffprobe,
                        ffprobeSrc,
                        [GetVersionFlag(ExternalToolKind.Ffprobe)],
                        ct).ConfigureAwait(false);
                    if (!ffprobeProbe.Compatible)
                    {
                        throw new InvalidOperationException($"Extracted ffprobe executable failed version probe: {ffprobeProbe.Note}");
                    }

                    stagedMoves.Add((ffprobeSrc, Path.Combine(targetDir, "ffprobe.exe")));
                }
            }
            else
            {
                throw new NotSupportedException($"Unsupported tool package format: {ext}");
            }

            if (_activityCoordinator is not null)
            {
                IDisposable activationGate = _activityCoordinator.BeginExclusiveActivation(out Task waitForIdleTask);
                if (!waitForIdleTask.IsCompleted)
                {
                    string pendingLabel = !string.IsNullOrWhiteSpace(stagedProbe.Version)
                        ? stagedProbe.Version!
                        : manifestChannel;
                    _pendingToolVersions[kind] = pendingLabel;
                    _observability?.Log(
                        TraceLogLevel.Info,
                        "toolchain.deferred",
                        $"Active downloads in progress ({_activityCoordinator.ActiveWorkCount}); deferring {kind} activation ({pendingLabel}) until idle.");

                    transferredOwnership = true;
                    Task deferredTask = Task.Run(async () =>
                    {
                        try
                        {
                            await waitForIdleTask.ConfigureAwait(false);
                            await _updateLock.WaitAsync().ConfigureAwait(false);
                            try
                            {
                                EmitDownloadProgress(new ToolDownloadProgressPayload(kind, "installing", 0, null, null, null));
                                await CommitStagedToolFilesAsync(
                                    kind,
                                    targetDir,
                                    stagingDir,
                                    stagedMoves,
                                    stagedProbe.Version,
                                    manifestChannel,
                                    actualPackageSha,
                                    CancellationToken.None).ConfigureAwait(false);
                            }
                            finally
                            {
                                _pendingToolVersions.TryRemove(kind, out _);
                                PotBundleManager.TryDeleteDirectoryExtended(stagingDir);
                                _updateLock.Release();
                            }
                        }
                        catch (Exception ex)
                        {
                            _observability?.Log(TraceLogLevel.Error, "toolchain.deferred", $"Deferred {kind} commit failed: {ex.Message}");
                        }
                        finally
                        {
                            activationGate.Dispose();
                        }

                        if (_onDeferredCommitCompleted is not null)
                        {
                            try
                            {
                                await _onDeferredCommitCompleted().ConfigureAwait(false);
                            }
                            catch
                            {
                                // Best-effort post-commit notification.
                            }
                        }
                    });

                    Task? existingTask = PendingActivationTask;
                    PendingActivationTask = existingTask is { IsCompleted: false }
                        ? Task.WhenAll(existingTask, deferredTask)
                        : deferredTask;

                    string targetExe = Path.Combine(targetDir, primaryName);
                    ToolStatusRecord currentStatus = await ProbeBinaryAsync(kind, targetExe, [GetVersionFlag(kind)], ct).ConfigureAwait(false);
                    return currentStatus with
                    {
                        StatusCode = "tool_pending_apply",
                        PendingVersion = pendingLabel,
                        Channel = kind == ExternalToolKind.YtDlp ? manifestChannel : currentStatus.Channel,
                    };
                }

                try
                {
                    EmitDownloadProgress(new ToolDownloadProgressPayload(kind, "installing", 0, null, null, null));
                    await CommitStagedToolFilesAsync(
                        kind,
                        targetDir,
                        stagingDir,
                        stagedMoves,
                        stagedProbe.Version,
                        manifestChannel,
                        actualPackageSha,
                        ct).ConfigureAwait(false);
                    return await ProbeBinaryAsync(kind, Path.Combine(targetDir, primaryName), [GetVersionFlag(kind)], ct).ConfigureAwait(false);
                }
                finally
                {
                    activationGate.Dispose();
                }
            }

            EmitDownloadProgress(new ToolDownloadProgressPayload(kind, "installing", 0, null, null, null));
            await CommitStagedToolFilesAsync(
                kind,
                targetDir,
                stagingDir,
                stagedMoves,
                stagedProbe.Version,
                manifestChannel,
                actualPackageSha,
                ct).ConfigureAwait(false);
            return await ProbeBinaryAsync(kind, Path.Combine(targetDir, primaryName), [GetVersionFlag(kind)], ct).ConfigureAwait(false);
        }
        finally
        {
            if (!transferredOwnership)
            {
                PotBundleManager.TryDeleteDirectoryExtended(stagingDir);
            }

            _updateLock.Release();
        }
    }

    private async Task CommitStagedToolFilesAsync(
        ExternalToolKind kind,
        string targetDir,
        string stagingDir,
        IReadOnlyList<(string SourcePath, string DestPath)> stagedMoves,
        string? installedVersion,
        string manifestChannel,
        string packageSha256,
        CancellationToken ct)
    {
        string journalPath = Path.Combine(_paths.TempDir, ".install-journal.json");
        await WriteJournalAsync(journalPath, targetDir, stagingDir, ct).ConfigureAwait(false);

        foreach ((string srcPath, string destPath) in stagedMoves)
        {
            File.Move(srcPath, destPath, overwrite: true);
        }

        if (kind != ExternalToolKind.PotProvider)
        {
            WriteToolManifest(
                targetDir,
                installedVersion,
                kind == ExternalToolKind.YtDlp ? manifestChannel : "stable",
                packageSha256,
                DateTimeOffset.UtcNow);
        }

        DeleteFileQuietly(journalPath);
    }

    public static void ExtractArchiveSafely(string archivePath, string destinationDirectory)
    {
        string normalizedRoot = Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(destinationDirectory))
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(normalizedRoot));

        using IArchive archive = ArchiveFactory.OpenArchive(
            AppPaths.EnsureExtendedLengthPrefix(archivePath),
            ReaderOptions.ForFilePath);

        if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
        {
            using IReader reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                WriteSafeArchiveEntry(
                    normalizedRoot,
                    reader.Entry.Key,
                    reader.Entry.IsDirectory,
                    dest => reader.WriteEntryToFile(dest, new ExtractionOptions
                    {
                        ExtractFullPath = false,
                        Overwrite = true,
                    }));
            }

            return;
        }

        foreach (IArchiveEntry entry in archive.Entries)
        {
            WriteSafeArchiveEntry(
                normalizedRoot,
                entry.Key,
                entry.IsDirectory,
                dest =>
                {
                    using Stream inStream = entry.OpenEntryStream();
                    using FileStream outStream = new(dest, FileMode.Create, FileAccess.Write, FileShare.None);
                    inStream.CopyTo(outStream);
                });
        }
    }

    private static void WriteSafeArchiveEntry(
        string normalizedRoot,
        string? entryKey,
        bool isDirectory,
        Action<string> writeFile)
    {
        if (isDirectory || string.IsNullOrWhiteSpace(entryKey))
        {
            return;
        }

        string cleanRel = entryKey.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        string fullDest = Path.GetFullPath(Path.Combine(normalizedRoot, cleanRel));
        if (!fullDest.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Blocked unsafe archive entry path: {entryKey}");
        }

        string extDest = AppPaths.EnsureExtendedLengthPrefix(fullDest);
        string? entryDir = Path.GetDirectoryName(extDest);
        if (!string.IsNullOrWhiteSpace(entryDir))
        {
            Directory.CreateDirectory(entryDir);
        }

        writeFile(extDest);
    }

    public void RecoverIncompleteInstallJournal()
    {
        string potJournal = Path.Combine(_paths.ToolsRoot, ".pot-install-journal.json");
        if (File.Exists(potJournal))
        {
            RecoverPotInstallJournal(potJournal);
        }

        string legacyJournal = Path.Combine(_paths.TempDir, ".install-journal.json");
        if (File.Exists(legacyJournal))
        {
            DeleteFileQuietly(legacyJournal);
        }
    }

    internal PotBundleInspection InspectPotBundleInternal(
        bool verifyManifestHashes = false,
        string? liveServerVersion = null) =>
        PotBundleManager.InspectBundle(
            GetPotRootDir(),
            GetPotPluginPath(),
            verifyManifestHashes,
            liveServerVersion ?? _potSupervisor?.RunningVersion,
            PendingPotVersion);

    private ToolStatusRecord InspectPotBundle()
    {
        PotBundleInspection info = InspectPotBundleInternal(verifyManifestHashes: false);
        string mainTs = Path.Combine(AppPaths.StripExtendedLengthPrefix(GetPotServerDir()), "src", "main.ts");
        return new ToolStatusRecord(
            ExternalToolKind.PotProvider,
            mainTs,
            info.ServerExists,
            info.Version,
            info.Compatible,
            info.Detail,
            info.StatusCode,
            PendingPotVersion);
    }

    /// <summary>
    /// Repairs the YouTube verification toolchain by ensuring compatible Deno (&gt;= 2.9.7, &lt; 3.0.0),
    /// restarting a healthy bundle if intact, or reinstalling the current/latest lockstep release.
    /// </summary>
    public async Task<ToolStatusRecord> RepairPotAsync(CancellationToken ct = default)
    {
        if (!File.Exists(GetDenoPath()))
        {
            await DownloadAndApplyToolUpdateAsync(ExternalToolKind.Deno, YtDlpChannelKind.Sabr, explicitDownloadUrl: null, explicitExpectedSha256: null, ct).ConfigureAwait(false);
        }

        DenoValidationResult deno = await ValidateDenoForPotAsync(ct).ConfigureAwait(false);
        if (!deno.Compatible)
        {
            throw new ToolchainException(deno.StatusCode, deno.Detail);
        }

        PotBundleInspection fullCheck = InspectPotBundleInternal(verifyManifestHashes: true, liveServerVersion: null);
        if (fullCheck.Compatible)
        {
            if (_potSupervisor is null)
            {
                return InspectPotBundle();
            }

            _potSupervisor.Stop();
            if (await _potSupervisor.EnsureStartedAsync(ct: ct).ConfigureAwait(false))
            {
                return InspectPotBundle();
            }
        }

        string? currentVer = fullCheck.Version
            ?? PotBundleManager.TryReadPackageVersion(Path.Combine(AppPaths.StripExtendedLengthPrefix(GetPotServerDir()), "package.json"));

        return await DownloadAndApplyPotUpdateAsync(
            explicitDownloadUrl: null,
            ct,
            targetVersionTag: currentVer).ConfigureAwait(false);
    }

    private async Task<ToolStatusRecord> DownloadAndApplyPotUpdateAsync(
        string? explicitDownloadUrl,
        CancellationToken ct,
        string? targetVersionTag = null)
    {
        DenoValidationResult deno = await ValidateDenoForPotAsync(ct).ConfigureAwait(false);
        if (!deno.Compatible)
        {
            throw new ToolchainException(deno.StatusCode, deno.Detail);
        }

        string? pluginUrl = null;
        string? version = null;
        string? rawTag = null;
        string? expectedPluginSha = null;

        if (!string.IsNullOrWhiteSpace(targetVersionTag))
        {
            (string Ver, string Tag, string Url, string? Sha)? pinned = await TryResolvePotReleaseByTagAsync(targetVersionTag, ct).ConfigureAwait(false);
            if (pinned is not null)
            {
                version = pinned.Value.Ver;
                rawTag = pinned.Value.Tag;
                pluginUrl = pinned.Value.Url;
                expectedPluginSha = pinned.Value.Sha;
            }
        }

        if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(rawTag) || string.IsNullOrWhiteSpace(pluginUrl))
        {
            ToolReleaseCheckResult check = await CheckToolUpdateAsync(ExternalToolKind.PotProvider, YtDlpChannelKind.Sabr, forceRefresh: true, ct).ConfigureAwait(false);
            pluginUrl = !string.IsNullOrWhiteSpace(explicitDownloadUrl) ? explicitDownloadUrl : check.DownloadUrl;
            version = check.LatestVersion;

            ReleaseCacheStore cache = LoadReleaseCache();
            cache.Entries.TryGetValue("pot_provider:stable", out CachedReleaseEntry? cachedEntry);
            rawTag = cachedEntry?.RawTag ?? version;
            expectedPluginSha = check.ExpectedSha256 ?? cachedEntry?.ExpectedSha256;
        }
        else if (!string.IsNullOrWhiteSpace(explicitDownloadUrl))
        {
            pluginUrl = explicitDownloadUrl;
        }

        if (string.IsNullOrWhiteSpace(pluginUrl) || string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(rawTag))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotMetadataInvalid, "Failed to resolve upstream pot-provider release metadata.");
        }

        string sourceUrl = $"{GitHubDownloadBaseUrl.TrimEnd('/')}/Brainicism/bgutil-ytdlp-pot-provider/archive/refs/tags/{rawTag}.zip";

        await _updateLock.WaitAsync(ct).ConfigureAwait(false);
        _paths.EnsureCreated();
        string stageRoot = Path.Combine(_paths.TempDir, $"pot_online_{Guid.NewGuid():N}");
        bool transferredOwnership = false;

        try
        {
            Directory.CreateDirectory(stageRoot);
            string downloadedPluginZip = Path.Combine(stageRoot, "download-plugin.zip");
            string downloadedSourceZip = Path.Combine(stageRoot, "download-source.zip");

            _observability?.Log(TraceLogLevel.Info, "pot.download", $"Downloading plugin asset {pluginUrl}");
            ComponentHttpDownloader downloader = CreateDownloader();
            await downloader.DownloadFileAsync(ExternalToolKind.PotProvider, new Uri(pluginUrl), downloadedPluginZip, EmitDownloadProgress, ct).ConfigureAwait(false);

            EmitDownloadProgress(new ToolDownloadProgressPayload(ExternalToolKind.PotProvider, "verifying", 0, null, null, null));
            string actualPluginSha = PotBundleManager.ComputeSha256Hex(downloadedPluginZip);
            if (!string.IsNullOrWhiteSpace(expectedPluginSha)
                && !string.Equals(actualPluginSha, expectedPluginSha, StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolchainException(
                    ContractCodeCatalog.IpcErrors.PotHashMismatch,
                    $"Plugin archive SHA-256 mismatch: expected {expectedPluginSha}, got {actualPluginSha}");
            }

            _observability?.Log(TraceLogLevel.Info, "pot.download", $"Plugin SHA-256 verified ({actualPluginSha[..12]}...); downloading tag archive {sourceUrl}");
            await downloader.DownloadFileAsync(ExternalToolKind.PotProvider, new Uri(sourceUrl), downloadedSourceZip, EmitDownloadProgress, ct).ConfigureAwait(false);

            EmitDownloadProgress(new ToolDownloadProgressPayload(ExternalToolKind.PotProvider, "extracting", 0, null, null, null));
            string extractedSourceDir = Path.Combine(stageRoot, "source");
            PotBundleManager.ExtractUpstreamSourceZip(downloadedSourceZip, extractedSourceDir);

            string? srcPkgVer = PotBundleManager.TryReadPackageVersion(Path.Combine(extractedSourceDir, "server", "package.json"));
            if (!string.Equals(srcPkgVer, version, StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolchainException(
                    ContractCodeCatalog.IpcErrors.PotPackageIdentity,
                    $"Source server/package.json version '{srcPkgVer}' != release version '{version}'.");
            }

            string candidatePotDir = Path.Combine(stageRoot, "bundle", "pot-provider");
            string candidatePluginRoot = Path.Combine(stageRoot, "bundle", "yt-dlp-plugins");
            string candidatePluginZip = Path.Combine(candidatePluginRoot, PotBundleManager.PluginArchiveFileName);
            Directory.CreateDirectory(candidatePotDir);
            Directory.CreateDirectory(candidatePluginRoot);

            CopyDirectoryExtended(Path.Combine(extractedSourceDir, "server"), Path.Combine(candidatePotDir, "server"));
            File.Copy(
                AppPaths.EnsureExtendedLengthPrefix(Path.Combine(extractedSourceDir, "LICENSE")),
                AppPaths.EnsureExtendedLengthPrefix(Path.Combine(candidatePotDir, "LICENSE")),
                overwrite: true);

            PotBundleManager.VerifyAndCopyReleasePlugin(downloadedPluginZip, extractedSourceDir, candidatePluginZip);

            await BuildAndPreAcceptCandidateAsync(
                deno,
                stageRoot,
                candidatePotDir,
                candidatePluginRoot,
                candidatePluginZip,
                version,
                rawTag,
                sourceUrl,
                pluginUrl,
                runDenoInstall: true,
                ct).ConfigureAwait(false);

            EmitDownloadProgress(new ToolDownloadProgressPayload(ExternalToolKind.PotProvider, "installing", 0, null, null, null));
            (ToolStatusRecord result, bool ownershipTransferred) = await ActivatePreparedPotBundleAsync(
                stageRoot,
                candidatePotDir,
                candidatePluginZip,
                version,
                ct).ConfigureAwait(false);
            transferredOwnership = ownershipTransferred;
            return result;
        }
        finally
        {
            if (!transferredOwnership)
            {
                PotBundleManager.TryDeleteDirectoryExtended(stageRoot);
            }

            _updateLock.Release();
        }
    }

    private async Task<ToolStatusRecord> ImportLocalPotPackageAsync(string sourcePackagePath, CancellationToken ct)
    {
        DenoValidationResult deno = await ValidateDenoForPotAsync(ct).ConfigureAwait(false);
        if (!deno.Compatible)
        {
            throw new ToolchainException(deno.StatusCode, deno.Detail);
        }

        await _updateLock.WaitAsync(ct).ConfigureAwait(false);
        _paths.EnsureCreated();
        string stageRoot = Path.Combine(_paths.TempDir, $"pot_import_{Guid.NewGuid():N}");
        bool transferredOwnership = false;

        try
        {
            Directory.CreateDirectory(stageRoot);
            string ext = Path.GetExtension(sourcePackagePath).ToLowerInvariant();
            if (ext is not (".zip" or ".7z"))
            {
                throw new NotSupportedException($"Unsupported pot-provider package format: {ext}");
            }

            // Format 3 quick check (plugin-only .zip): validate directly as a zip without network access.
            if (ext == ".zip" && PotBundleManager.TryReadPluginArchiveVersion(sourcePackagePath, out string? pluginOnlyVer, out string? _))
            {
                return await PreparePluginOnlyImportAsync(
                    deno,
                    stageRoot,
                    sourcePackagePath,
                    pluginOnlyVer!,
                    transferOwnershipCallback: transferred => transferredOwnership = transferred,
                    ct).ConfigureAwait(false);
            }

            string extractDir = Path.Combine(stageRoot, "extract");
            ExtractArchiveSafely(sourcePackagePath, extractDir);

            string? mainTsPath = Directory.EnumerateFiles(
                AppPaths.EnsureExtendedLengthPrefix(extractDir),
                "main.ts",
                SearchOption.AllDirectories)
                .FirstOrDefault(p => string.Equals(Path.GetFileName(Path.GetDirectoryName(p)), "src", StringComparison.OrdinalIgnoreCase));

            if (mainTsPath is null)
            {
                string? unpackedPluginEntry = Directory.EnumerateFiles(
                    AppPaths.EnsureExtendedLengthPrefix(extractDir),
                    "getpot_bgutil.py",
                    SearchOption.AllDirectories)
                    .FirstOrDefault();

                if (unpackedPluginEntry is not null && Directory.EnumerateFiles(AppPaths.EnsureExtendedLengthPrefix(extractDir), "main.ts", SearchOption.AllDirectories).FirstOrDefault() is null)
                {
                    string packedZip = Path.Combine(stageRoot, PotBundleManager.PluginArchiveFileName);
                    string extractorDir = Path.GetDirectoryName(unpackedPluginEntry)!;
                    string pluginParent = Path.GetDirectoryName(Path.GetDirectoryName(extractorDir)!)!;
                    PackPluginDirectoryAsZip(pluginParent, packedZip);
                    if (!PotBundleManager.TryReadPluginArchiveVersion(packedZip, out string? packedVer, out string? err))
                    {
                        throw new ToolchainException(err ?? ContractCodeCatalog.IpcErrors.PotPackageCorrupt, "Invalid plugin archive.");
                    }

                    return await PreparePluginOnlyImportAsync(
                        deno,
                        stageRoot,
                        packedZip,
                        packedVer!,
                        transferOwnershipCallback: transferred => transferredOwnership = transferred,
                        ct).ConfigureAwait(false);
                }

                throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageIncomplete, "Archive is not a recognized POT bundle, source archive, or plugin zip.");
            }

            string srcServerDir = AppPaths.StripExtendedLengthPrefix(Path.GetDirectoryName(Path.GetDirectoryName(mainTsPath)!)!);
            bool hasNodeModules = Directory.Exists(AppPaths.EnsureExtendedLengthPrefix(Path.Combine(srcServerDir, "node_modules")));

            string candidatePotDir = Path.Combine(stageRoot, "bundle", "pot-provider");
            string candidatePluginRoot = Path.Combine(stageRoot, "bundle", "yt-dlp-plugins");
            string candidatePluginZip = Path.Combine(candidatePluginRoot, PotBundleManager.PluginArchiveFileName);
            Directory.CreateDirectory(candidatePotDir);
            Directory.CreateDirectory(candidatePluginRoot);

            if (hasNodeModules)
            {
                // Format 1: Complete offline bundle (pure offline, zero network).
                string bundleParent = Path.GetDirectoryName(srcServerDir)!;
                CopyDirectoryExtended(srcServerDir, Path.Combine(candidatePotDir, "server"));

                string srcLicense = Path.Combine(bundleParent, "LICENSE");
                if (File.Exists(AppPaths.EnsureExtendedLengthPrefix(srcLicense)))
                {
                    File.Copy(AppPaths.EnsureExtendedLengthPrefix(srcLicense), AppPaths.EnsureExtendedLengthPrefix(Path.Combine(candidatePotDir, "LICENSE")), overwrite: true);
                }

                string srcManifest = Path.Combine(bundleParent, "manifest.json");
                bool copiedManifest = File.Exists(AppPaths.EnsureExtendedLengthPrefix(srcManifest));
                if (copiedManifest)
                {
                    File.Copy(AppPaths.EnsureExtendedLengthPrefix(srcManifest), AppPaths.EnsureExtendedLengthPrefix(Path.Combine(candidatePotDir, "manifest.json")), overwrite: true);
                }

                LocateOrBuildPluginZipFromExtracted(extractDir, candidatePluginZip);
                if (!PotBundleManager.TryReadPluginArchiveVersion(candidatePluginZip, out string? fullPluginVer, out string? pluginErr)
                    || string.IsNullOrWhiteSpace(fullPluginVer))
                {
                    throw new ToolchainException(pluginErr ?? ContractCodeCatalog.IpcErrors.PotPackageIncomplete, "Full POT bundle lacks valid yt-dlp plugin.");
                }

                string? pkgVer = PotBundleManager.TryReadPackageVersion(Path.Combine(candidatePotDir, "server", "package.json"));
                if (!string.IsNullOrWhiteSpace(pkgVer)
                    && !string.Equals(pkgVer, fullPluginVer, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ToolchainException(
                        ContractCodeCatalog.IpcErrors.PotVersionMismatch,
                        $"Bundle server version '{pkgVer}' != plugin version '{fullPluginVer}'.");
                }

                if (copiedManifest)
                {
                    PotBundleInspection check = PotBundleManager.InspectBundle(candidatePotDir, candidatePluginZip, verifyManifestHashes: Hooks is null);
                    if (!check.Compatible)
                    {
                        throw new ToolchainException(check.StatusCode, check.Detail);
                    }
                }
                else
                {
                    PotBundleManager.WritePotManifest(candidatePotDir, candidatePluginZip, fullPluginVer);
                }

                await RunPreAcceptanceStepAsync(deno, candidatePotDir, candidatePluginRoot, fullPluginVer, ct).ConfigureAwait(false);
                (ToolStatusRecord res1, bool tr1) = await ActivatePreparedPotBundleAsync(stageRoot, candidatePotDir, candidatePluginZip, fullPluginVer, ct).ConfigureAwait(false);
                transferredOwnership = tr1;
                return res1;
            }
            else
            {
                // Format 2: Upstream source archive (builds plugin zip + runs deno install online).
                string srcParentDir = Path.GetDirectoryName(srcServerDir)!;
                string denoLock = Path.Combine(srcServerDir, "deno.lock");
                if (!File.Exists(AppPaths.EnsureExtendedLengthPrefix(denoLock)))
                {
                    throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageIncomplete, "Source archive missing server/deno.lock.");
                }

                CopyDirectoryExtended(srcServerDir, Path.Combine(candidatePotDir, "server"));
                string srcLicense = Path.Combine(srcParentDir, "LICENSE");
                if (File.Exists(AppPaths.EnsureExtendedLengthPrefix(srcLicense)))
                {
                    File.Copy(AppPaths.EnsureExtendedLengthPrefix(srcLicense), AppPaths.EnsureExtendedLengthPrefix(Path.Combine(candidatePotDir, "LICENSE")), overwrite: true);
                }

                PotBundleManager.BuildPluginZipFromSource(srcParentDir, candidatePluginZip);
                if (!PotBundleManager.TryReadPluginArchiveVersion(candidatePluginZip, out string? pluginVer, out string? err)
                    || string.IsNullOrWhiteSpace(pluginVer))
                {
                    throw new ToolchainException(err ?? ContractCodeCatalog.IpcErrors.PotPackageIdentity, "Source plugin version unreadable.");
                }

                string? pkgVer = PotBundleManager.TryReadPackageVersion(Path.Combine(candidatePotDir, "server", "package.json"));
                if (!string.Equals(pkgVer, pluginVer, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ToolchainException(
                        ContractCodeCatalog.IpcErrors.PotVersionMismatch,
                        $"Source server package.json '{pkgVer}' != plugin '{pluginVer}'.");
                }

                await BuildAndPreAcceptCandidateAsync(
                    deno,
                    stageRoot,
                    candidatePotDir,
                    candidatePluginRoot,
                    candidatePluginZip,
                    pluginVer,
                    rawTag: pluginVer,
                    sourceUrl: null,
                    pluginUrl: null,
                    runDenoInstall: true,
                    ct).ConfigureAwait(false);

                (ToolStatusRecord res2, bool tr2) = await ActivatePreparedPotBundleAsync(stageRoot, candidatePotDir, candidatePluginZip, pluginVer, ct).ConfigureAwait(false);
                transferredOwnership = tr2;
                return res2;
            }
        }
        finally
        {
            if (!transferredOwnership)
            {
                PotBundleManager.TryDeleteDirectoryExtended(stageRoot);
            }

            _updateLock.Release();
        }
    }

    private async Task<ToolStatusRecord> PreparePluginOnlyImportAsync(
        DenoValidationResult deno,
        string stageRoot,
        string pluginZipPath,
        string pluginVersion,
        Action<bool> transferOwnershipCallback,
        CancellationToken ct)
    {
        // Format 3: NEVER hit the network! Only replace if installed server matches pluginVersion.
        string existingServer = GetPotServerDir();
        string existingManifest = Path.Combine(GetPotRootDir(), "manifest.json");
        string mainTs = Path.Combine(AppPaths.StripExtendedLengthPrefix(existingServer), "src", "main.ts");
        if (!File.Exists(AppPaths.EnsureExtendedLengthPrefix(mainTs)) || !File.Exists(AppPaths.EnsureExtendedLengthPrefix(existingManifest)))
        {
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotPluginVersionMismatch,
                "Cannot import standalone plugin zip because verification server is not installed.");
        }

        string? installedVer = null;
        using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(AppPaths.EnsureExtendedLengthPrefix(existingManifest), Utf8NoBom)))
        {
            if (doc.RootElement.TryGetProperty("upstream_version", out JsonElement upEl) && !string.IsNullOrWhiteSpace(upEl.GetString()))
            {
                installedVer = upEl.GetString()!.Trim().TrimStart('v', 'V');
            }
            else if (doc.RootElement.TryGetProperty("version", out JsonElement vEl) && !string.IsNullOrWhiteSpace(vEl.GetString()))
            {
                installedVer = vEl.GetString()!.Trim().TrimStart('v', 'V');
            }
        }

        string? pkgVer = PotBundleManager.TryReadPackageVersion(Path.Combine(AppPaths.StripExtendedLengthPrefix(existingServer), "package.json"));
        string? effectiveServerVer = installedVer ?? pkgVer;
        if (!string.Equals(effectiveServerVer, pluginVersion, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(pkgVer) && !string.Equals(pkgVer, pluginVersion, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotPluginVersionMismatch,
                $"Plugin v{pluginVersion} does not match installed server v{effectiveServerVer ?? "none"}.");
        }

        string candidatePotDir = Path.Combine(stageRoot, "bundle", "pot-provider");
        string candidatePluginRoot = Path.Combine(stageRoot, "bundle", "yt-dlp-plugins");
        string candidatePluginZip = Path.Combine(candidatePluginRoot, PotBundleManager.PluginArchiveFileName);
        Directory.CreateDirectory(candidatePotDir);
        Directory.CreateDirectory(candidatePluginRoot);

        CopyDirectoryExtended(existingServer, Path.Combine(candidatePotDir, "server"));
        string existingLicense = Path.Combine(GetPotRootDir(), "LICENSE");
        if (File.Exists(AppPaths.EnsureExtendedLengthPrefix(existingLicense)))
        {
            File.Copy(
                AppPaths.EnsureExtendedLengthPrefix(existingLicense),
                AppPaths.EnsureExtendedLengthPrefix(Path.Combine(candidatePotDir, "LICENSE")),
                overwrite: true);
        }

        File.Copy(AppPaths.EnsureExtendedLengthPrefix(pluginZipPath), AppPaths.EnsureExtendedLengthPrefix(candidatePluginZip), overwrite: true);
        PotBundleManager.WritePotManifest(candidatePotDir, candidatePluginZip, pluginVersion);

        await RunPreAcceptanceStepAsync(deno, candidatePotDir, candidatePluginRoot, pluginVersion, ct).ConfigureAwait(false);

        (ToolStatusRecord res, bool transferred) = await ActivatePreparedPotBundleAsync(
            stageRoot,
            candidatePotDir,
            candidatePluginZip,
            pluginVersion,
            ct).ConfigureAwait(false);
        transferOwnershipCallback(transferred);
        return res;
    }

    private async Task BuildAndPreAcceptCandidateAsync(
        DenoValidationResult deno,
        string stageRoot,
        string candidatePotDir,
        string candidatePluginRoot,
        string candidatePluginZip,
        string version,
        string? rawTag,
        string? sourceUrl,
        string? pluginUrl,
        bool runDenoInstall,
        CancellationToken ct)
    {
        if (runDenoInstall)
        {
            string candidateServerDir = Path.Combine(candidatePotDir, "server");
            if (Hooks?.InstallDependenciesAsync is not null)
            {
                await Hooks.InstallDependenciesAsync(GetDenoPath(), candidateServerDir, stageRoot, ct).ConfigureAwait(false);
            }
            else
            {
                await PotBundleManager.InstallDenoDependenciesAsync(
                    GetDenoPath(),
                    candidateServerDir,
                    stageRoot,
                    _settings?.GetSnapshot(),
                    _observability,
                    ct).ConfigureAwait(false);

                PotPruneSummary pruned = PotBundleManager.PruneNodeModules(candidateServerDir);
                _observability?.Log(
                    TraceLogLevel.Info,
                    "pot.install",
                    $"Pruned node_modules: {pruned.BeforeBytes / 1048576.0:F2} -> {pruned.AfterBytes / 1048576.0:F2} MiB (-{pruned.RemovedFiles} files, -{pruned.RemovedPackages} dev packages)");
            }
        }

        PotBundleManager.WritePotManifest(candidatePotDir, candidatePluginZip, version, rawTag, sourceUrl, pluginUrl);
        await RunPreAcceptanceStepAsync(deno, candidatePotDir, candidatePluginRoot, version, ct).ConfigureAwait(false);
    }

    private async Task RunPreAcceptanceStepAsync(
        DenoValidationResult deno,
        string candidatePotDir,
        string candidatePluginRoot,
        string version,
        CancellationToken ct)
    {
        if (Hooks?.RunOfflinePreAcceptanceAsync is not null)
        {
            await Hooks.RunOfflinePreAcceptanceAsync(
                GetDenoPath(),
                GetYtDlpPath(),
                candidatePotDir,
                candidatePluginRoot,
                version,
                ct).ConfigureAwait(false);
            return;
        }

        await PotBundleManager.RunOfflinePreAcceptanceAsync(
            GetDenoPath(),
            GetYtDlpPath(),
            candidatePotDir,
            candidatePluginRoot,
            version,
            _paths,
            _observability,
            ct).ConfigureAwait(false);
    }

    private async Task<(ToolStatusRecord Record, bool OwnershipTransferred)> ActivatePreparedPotBundleAsync(
        string stageRoot,
        string stagedPotDir,
        string stagedPluginZip,
        string version,
        CancellationToken ct)
    {
        if (_activityCoordinator is null)
        {
            await CommitPotBundleTransactionAsync(stagedPotDir, stagedPluginZip, version, ct).ConfigureAwait(false);
            return (InspectPotBundle(), false);
        }

        IDisposable activationGate = _activityCoordinator.BeginExclusiveActivation(out Task waitForIdleTask);
        if (waitForIdleTask.IsCompleted)
        {
            try
            {
                await CommitPotBundleTransactionAsync(stagedPotDir, stagedPluginZip, version, ct).ConfigureAwait(false);
                return (InspectPotBundle(), false);
            }
            finally
            {
                activationGate.Dispose();
            }
        }

        PendingPotVersion = version;
        _observability?.Log(
            TraceLogLevel.Info,
            "pot.deferred",
            $"Active downloads in progress ({_activityCoordinator.ActiveWorkCount}); deferring POT v{version} activation until idle.");

        PendingActivationTask = Task.Run(async () =>
        {
            try
            {
                await waitForIdleTask.ConfigureAwait(false);
                await _updateLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    await CommitPotBundleTransactionAsync(stagedPotDir, stagedPluginZip, version, CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    PendingPotVersion = null;
                    PotBundleManager.TryDeleteDirectoryExtended(stageRoot);
                    _updateLock.Release();
                }
            }
            catch (Exception ex)
            {
                _observability?.Log(TraceLogLevel.Error, "pot.deferred", $"Deferred POT commit failed: {ex.Message}");
            }
            finally
            {
                activationGate.Dispose();
            }

            if (_onDeferredCommitCompleted is not null)
            {
                try
                {
                    await _onDeferredCommitCompleted().ConfigureAwait(false);
                }
                catch
                {
                    // Best effort post-commit notification.
                }
            }
        });

        return (InspectPotBundle(), true);
    }

    private async Task CommitPotBundleTransactionAsync(
        string stagedPotDir,
        string stagedPluginZip,
        string newVersion,
        CancellationToken ct)
    {
        RecoverIncompleteInstallJournal();

        string potRoot = GetPotRootDir();
        string pluginRoot = GetPotPluginDir();
        Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(potRoot));
        Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(pluginRoot));

        string serverTarget = GetPotServerDir();
        string manifestTarget = Path.Combine(potRoot, "manifest.json");
        string pluginTarget = GetPotPluginPath();

        string stagedServer = Path.Combine(stagedPotDir, "server");
        string stagedManifest = Path.Combine(stagedPotDir, "manifest.json");
        string stagedLicense = Path.Combine(stagedPotDir, "LICENSE");

        string txId = Guid.NewGuid().ToString("N");
        string txDir = Path.Combine(_paths.ToolsRoot, $".pot-tx-{txId}");
        string journalPath = Path.Combine(_paths.ToolsRoot, ".pot-install-journal.json");
        Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(txDir));

        PotJournalEntry[] entries =
        [
            BuildJournalEntry(0, "server", serverTarget, txDir, isDirectory: true),
            BuildJournalEntry(1, "manifest", manifestTarget, txDir, isDirectory: false),
            BuildJournalEntry(2, "plugin", pluginTarget, txDir, isDirectory: false),
        ];

        // Backup existing 3 targets before stopping supervisor / mutating live paths.
        foreach (PotJournalEntry e in entries)
        {
            if (!e.Existed)
            {
                continue;
            }

            if (e.IsDirectory)
            {
                CopyDirectoryExtended(e.TargetPath, e.BackupPath);
            }
            else
            {
                File.Copy(AppPaths.EnsureExtendedLengthPrefix(e.TargetPath), AppPaths.EnsureExtendedLengthPrefix(e.BackupPath), overwrite: true);
            }
        }

        // Write uncommitted 3-item recovery journal.
        var journal = new PotInstallJournal(txDir, Committed: false, entries);
        File.WriteAllText(journalPath, JsonSerializer.Serialize(journal, CacheJsonOpts), Utf8NoBom);

        bool wasRunning = _potSupervisor?.ProcessId is not null;
        _potSupervisor?.Stop();

        try
        {
            // Target 0: server directory
            PotBundleManager.TryDeleteDirectoryExtended(serverTarget);
            CopyDirectoryExtended(stagedServer, serverTarget);
            Hooks?.OnAfterTargetReplaced?.Invoke(0);

            // Target 1: manifest.json (+ optional LICENSE)
            string extManifestTarget = AppPaths.EnsureExtendedLengthPrefix(manifestTarget);
            if (File.Exists(extManifestTarget))
            {
                File.Delete(extManifestTarget);
            }

            File.Copy(AppPaths.EnsureExtendedLengthPrefix(stagedManifest), extManifestTarget, overwrite: true);
            if (File.Exists(AppPaths.EnsureExtendedLengthPrefix(stagedLicense)))
            {
                File.Copy(
                    AppPaths.EnsureExtendedLengthPrefix(stagedLicense),
                    AppPaths.EnsureExtendedLengthPrefix(Path.Combine(potRoot, "LICENSE")),
                    overwrite: true);
            }

            Hooks?.OnAfterTargetReplaced?.Invoke(1);

            // Target 2: bgutil-ytdlp-pot-provider.zip
            string extPluginTarget = AppPaths.EnsureExtendedLengthPrefix(pluginTarget);
            if (File.Exists(extPluginTarget))
            {
                File.Delete(extPluginTarget);
            }

            File.Copy(AppPaths.EnsureExtendedLengthPrefix(stagedPluginZip), extPluginTarget, overwrite: true);
            Hooks?.OnAfterTargetReplaced?.Invoke(2);

            if (_potSupervisor is not null && (wasRunning || _settings?.GetSnapshot().PotEnabled == true))
            {
                bool started = await _potSupervisor.EnsureStartedAsync(ct: ct).ConfigureAwait(false);
                if (!started || !string.Equals(_potSupervisor.RunningVersion, newVersion, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ToolchainException(
                        ContractCodeCatalog.IpcErrors.PotHealthCheckFailed,
                        $"POT server failed post-commit health check on v{newVersion}.");
                }
            }

            journal = journal with { Committed = true };
            File.WriteAllText(journalPath, JsonSerializer.Serialize(journal, CacheJsonOpts), Utf8NoBom);
            PotBundleManager.TryDeleteDirectoryExtended(txDir);
            DeleteFileQuietly(journalPath);

            _observability?.Log(TraceLogLevel.Info, "pot.commit", $"Committed POT v{newVersion} (3 targets verified)");
        }
        catch
        {
            if (Hooks?.SimulateHardProcessCrashWithoutInProcessRollback == true)
            {
                throw;
            }

            _observability?.Log(TraceLogLevel.Warning, "pot.recover", $"Rolling back incomplete POT v{newVersion} transaction");
            RecoverPotInstallJournal(journalPath);
            if (_potSupervisor is not null && (wasRunning || _settings?.GetSnapshot().PotEnabled == true))
            {
                await _potSupervisor.EnsureStartedAsync(ct: CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }
    }

    private void RecoverPotInstallJournal(string journalPath)
    {
        try
        {
            PotInstallJournal? journal = JsonSerializer.Deserialize<PotInstallJournal>(
                File.ReadAllText(journalPath, Utf8NoBom),
                CacheJsonOpts);

            if (journal is { Entries.Count: > 0 })
            {
                if (!journal.Committed)
                {
                    foreach (PotJournalEntry entry in journal.Entries)
                    {
                        if (entry.IsDirectory)
                        {
                            PotBundleManager.TryDeleteDirectoryExtended(entry.TargetPath);
                            if (entry.Existed && Directory.Exists(AppPaths.EnsureExtendedLengthPrefix(entry.BackupPath)))
                            {
                                CopyDirectoryExtended(entry.BackupPath, entry.TargetPath);
                            }
                        }
                        else
                        {
                            string extTarget = AppPaths.EnsureExtendedLengthPrefix(entry.TargetPath);
                            if (File.Exists(extTarget))
                            {
                                File.Delete(extTarget);
                            }

                            if (entry.Existed && File.Exists(AppPaths.EnsureExtendedLengthPrefix(entry.BackupPath)))
                            {
                                string? parent = Path.GetDirectoryName(extTarget);
                                if (!string.IsNullOrWhiteSpace(parent))
                                {
                                    Directory.CreateDirectory(parent);
                                }

                                File.Copy(AppPaths.EnsureExtendedLengthPrefix(entry.BackupPath), extTarget, overwrite: true);
                            }
                        }
                    }

                    journal = journal with { Committed = true };
                    File.WriteAllText(journalPath, JsonSerializer.Serialize(journal, CacheJsonOpts), Utf8NoBom);
                }

                if (!string.IsNullOrWhiteSpace(journal.TransactionDir))
                {
                    PotBundleManager.TryDeleteDirectoryExtended(journal.TransactionDir);
                }
            }
        }
        catch (Exception ex)
        {
            _observability?.Log(TraceLogLevel.Warning, "pot.recover", $"POT install journal recovery warning: {ex.Message}");
        }
        finally
        {
            DeleteFileQuietly(journalPath);
        }
    }

    private static PotJournalEntry BuildJournalEntry(int idx, string name, string targetPath, string txDir, bool isDirectory)
    {
        string extTarget = AppPaths.EnsureExtendedLengthPrefix(targetPath);
        bool existed = isDirectory ? Directory.Exists(extTarget) : File.Exists(extTarget);
        return new PotJournalEntry(
            name,
            targetPath,
            Path.Combine(txDir, $"{idx}.bak"),
            existed,
            isDirectory);
    }

    private static void LocateOrBuildPluginZipFromExtracted(string extractDir, string destPluginZip)
    {
        string extDir = AppPaths.EnsureExtendedLengthPrefix(extractDir);
        string? existingZip = Directory.EnumerateFiles(extDir, PotBundleManager.PluginArchiveFileName, SearchOption.AllDirectories).FirstOrDefault();
        if (existingZip is not null)
        {
            File.Copy(AppPaths.EnsureExtendedLengthPrefix(existingZip), AppPaths.EnsureExtendedLengthPrefix(destPluginZip), overwrite: true);
            return;
        }

        string? pyEntry = Directory.EnumerateFiles(extDir, "getpot_bgutil.py", SearchOption.AllDirectories).FirstOrDefault();
        if (pyEntry is not null)
        {
            string extractorDir = Path.GetDirectoryName(pyEntry)!;
            string pluginRoot = Path.GetDirectoryName(Path.GetDirectoryName(extractorDir)!)!;
            PackPluginDirectoryAsZip(pluginRoot, destPluginZip);
        }
    }

    private static void PackPluginDirectoryAsZip(string pluginRootContainingYtDlpPlugins, string destPluginZip)
    {
        string extractorDir = Path.Combine(
            AppPaths.StripExtendedLengthPrefix(pluginRootContainingYtDlpPlugins),
            "yt_dlp_plugins",
            "extractor");
        string extExtractor = AppPaths.EnsureExtendedLengthPrefix(extractorDir);
        if (!Directory.Exists(extExtractor))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageIncomplete, "Plugin archive missing yt_dlp_plugins/extractor directory.");
        }

        string extDest = AppPaths.EnsureExtendedLengthPrefix(destPluginZip);
        using FileStream fs = new(extDest, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (string file in Directory.EnumerateFiles(extExtractor, "*.py", SearchOption.TopDirectoryOnly))
        {
            ZipArchiveEntry entry = archive.CreateEntry($"yt_dlp_plugins/extractor/{Path.GetFileName(file)}", CompressionLevel.Optimal);
            using Stream outStream = entry.Open();
            using FileStream inStream = File.OpenRead(file);
            inStream.CopyTo(outStream);
        }
    }

    private static void CopyDirectoryExtended(string sourceDir, string destDir)
    {
        string cleanSrc = Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(sourceDir));
        string extSrc = AppPaths.EnsureExtendedLengthPrefix(cleanSrc);
        string cleanDst = Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(destDir));
        string extDst = AppPaths.EnsureExtendedLengthPrefix(cleanDst);

        Directory.CreateDirectory(extDst);
        foreach (string subDir in Directory.EnumerateDirectories(extSrc, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(cleanSrc, AppPaths.StripExtendedLengthPrefix(subDir));
            Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(Path.Combine(cleanDst, rel)));
        }

        foreach (string file in Directory.EnumerateFiles(extSrc, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(cleanSrc, AppPaths.StripExtendedLengthPrefix(file));
            string dstFile = AppPaths.EnsureExtendedLengthPrefix(Path.Combine(cleanDst, rel));
            string? dstParent = Path.GetDirectoryName(dstFile);
            if (!string.IsNullOrWhiteSpace(dstParent))
            {
                Directory.CreateDirectory(dstParent);
            }

            File.Copy(file, dstFile, overwrite: true);
        }
    }

    private static void ValidateDenoCompatibilityIfNeeded(ExternalToolKind kind, string? version)
    {
        if (kind == ExternalToolKind.Deno && !PotBundleManager.IsDenoVersionInPotRange(version))
        {
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotRuntimeIncompatible,
                $"Deno '{version}' outside supported [{PotBundleManager.MinimumDenoVersion}, {PotBundleManager.MaximumExclusiveDenoVersion}) range.");
        }
    }

    private async Task<(string? Version, bool FfprobeHealthy, string? LocalExeSha256)> ProbeToolStateForCheckAsync(
        ExternalToolKind kind,
        CancellationToken ct)
    {
        if (kind == ExternalToolKind.PotProvider)
        {
            return (InspectPotBundle().Version, true, null);
        }

        string currentExe = GetToolExecutablePath(kind);
        ToolStatusRecord probe = await ProbeBinaryAsync(kind, currentExe, [GetVersionFlag(kind)], ct).ConfigureAwait(false);

        bool ffprobeHealthy = true;
        if (kind == ExternalToolKind.Ffmpeg)
        {
            ToolStatusRecord ffprobe = await ProbeBinaryAsync(
                ExternalToolKind.Ffprobe,
                GetFfprobePath(),
                [GetVersionFlag(ExternalToolKind.Ffprobe)],
                ct).ConfigureAwait(false);
            ffprobeHealthy = ffprobe.Exists && ffprobe.Compatible;
        }

        string? localSha = null;
        if (kind == ExternalToolKind.YtDlp && File.Exists(currentExe))
        {
            localSha = await ComputeFileSha256HexAsync(currentExe, ct).ConfigureAwait(false);
        }

        return (probe.Version, ffprobeHealthy, localSha);
    }

    private static bool TryParseYtDlpFfmpegBuildDate(string? version, out DateOnly buildDate)
    {
        buildDate = default;
        if (string.IsNullOrWhiteSpace(version)
            || version.Contains("gyan.dev", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Match match = FfmpegBuildDateRegex().Match(version);
        return match.Success
            && DateOnly.TryParseExact(match.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out buildDate)
            && buildDate.Year is >= 2020 and <= 2099;
    }

    private ToolReleaseCheckResult BuildToolReleaseResult(
        ExternalToolKind kind,
        string channelKey,
        string? currentVer,
        string? latestVersion,
        string? dlUrl,
        string? htmlUrl,
        string? expectedSha,
        bool rateLimited,
        int? rateLimitResetSeconds,
        bool fromCache,
        DateTimeOffset checkedAt,
        bool ffprobeHealthy = true,
        string? localExeSha = null)
    {
        string? normalizedExpectedSha = NormalizeSha256OrNull(expectedSha);

        if (rateLimited)
        {
            return new ToolReleaseCheckResult(
                kind,
                channelKey,
                currentVer,
                latestVersion,
                UpdateAvailable: false,
                DownloadUrl: null,
                htmlUrl,
                RateLimited: true,
                rateLimitResetSeconds,
                fromCache,
                checkedAt,
                LatestIncompatible: false,
                StatusCode: "toolchain_rate_limited",
                ExpectedSha256: normalizedExpectedSha);
        }

        if (kind == ExternalToolKind.Deno && !string.IsNullOrWhiteSpace(latestVersion) && !PotBundleManager.IsDenoVersionInPotRange(latestVersion))
        {
            return new ToolReleaseCheckResult(
                kind,
                channelKey,
                currentVer,
                latestVersion,
                UpdateAvailable: false,
                DownloadUrl: null,
                htmlUrl,
                RateLimited: false,
                RateLimitResetSeconds: null,
                fromCache,
                checkedAt,
                LatestIncompatible: true,
                StatusCode: "deno_release_incompatible",
                ExpectedSha256: null);
        }

        string? statusCode = null;
        if (kind == ExternalToolKind.PotProvider)
        {
            ToolStatusRecord potLocal = InspectPotBundle();
            statusCode = potLocal.StatusCode;
            currentVer = potLocal.Version;
        }

        if (_pendingToolVersions.ContainsKey(kind)
            || (kind == ExternalToolKind.PotProvider && !string.IsNullOrWhiteSpace(PendingPotVersion)))
        {
            return new ToolReleaseCheckResult(
                kind,
                channelKey,
                currentVer,
                latestVersion,
                UpdateAvailable: false,
                DownloadUrl: null,
                htmlUrl,
                RateLimited: false,
                RateLimitResetSeconds: null,
                fromCache,
                checkedAt,
                LatestIncompatible: false,
                StatusCode: "tool_pending_apply",
                ExpectedSha256: normalizedExpectedSha);
        }

        ToolInstallManifest? manifest = TryReadToolManifest(GetToolDirectory(kind));

        if (kind == ExternalToolKind.Ffmpeg && !string.IsNullOrWhiteSpace(currentVer))
        {
            if (!ffprobeHealthy)
            {
                return new ToolReleaseCheckResult(
                    kind,
                    channelKey,
                    currentVer,
                    latestVersion,
                    UpdateAvailable: !string.IsNullOrWhiteSpace(dlUrl),
                    dlUrl,
                    htmlUrl,
                    RateLimited: false,
                    RateLimitResetSeconds: null,
                    fromCache,
                    checkedAt,
                    LatestIncompatible: false,
                    StatusCode: "ffmpeg_ffprobe_missing",
                    ExpectedSha256: normalizedExpectedSha);
            }

            if (!TryParseYtDlpFfmpegBuildDate(currentVer, out DateOnly installedBuildDate))
            {
                return new ToolReleaseCheckResult(
                    kind,
                    channelKey,
                    currentVer,
                    latestVersion,
                    UpdateAvailable: false,
                    DownloadUrl: null,
                    htmlUrl,
                    RateLimited: false,
                    RateLimitResetSeconds: null,
                    fromCache,
                    checkedAt,
                    LatestIncompatible: false,
                    StatusCode: "ffmpeg_third_party_build",
                    ExpectedSha256: normalizedExpectedSha);
            }

            if (!string.IsNullOrWhiteSpace(normalizedExpectedSha)
                && !string.IsNullOrWhiteSpace(manifest?.PackageSha256)
                && string.Equals(manifest.Version, currentVer, StringComparison.OrdinalIgnoreCase)
                && string.Equals(manifest.PackageSha256, normalizedExpectedSha, StringComparison.OrdinalIgnoreCase))
            {
                return new ToolReleaseCheckResult(
                    kind,
                    channelKey,
                    currentVer,
                    latestVersion,
                    UpdateAvailable: false,
                    dlUrl,
                    htmlUrl,
                    RateLimited: false,
                    RateLimitResetSeconds: null,
                    fromCache,
                    checkedAt,
                    LatestIncompatible: false,
                    StatusCode: null,
                    ExpectedSha256: normalizedExpectedSha);
            }

            if (!string.IsNullOrWhiteSpace(latestVersion)
                && DateOnly.TryParseExact(latestVersion.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly remoteBuildDate))
            {
                if (remoteBuildDate <= installedBuildDate)
                {
                    return new ToolReleaseCheckResult(
                        kind,
                        channelKey,
                        currentVer,
                        latestVersion,
                        UpdateAvailable: false,
                        dlUrl,
                        htmlUrl,
                        RateLimited: false,
                        RateLimitResetSeconds: null,
                        fromCache,
                        checkedAt,
                        LatestIncompatible: false,
                        StatusCode: null,
                        ExpectedSha256: normalizedExpectedSha);
                }

                int ageDays = remoteBuildDate.DayNumber - installedBuildDate.DayNumber;
                if (ageDays < FfmpegFreshnessWindowDays)
                {
                    return new ToolReleaseCheckResult(
                        kind,
                        channelKey,
                        currentVer,
                        latestVersion,
                        UpdateAvailable: false,
                        dlUrl,
                        htmlUrl,
                        RateLimited: false,
                        RateLimitResetSeconds: null,
                        fromCache,
                        checkedAt,
                        LatestIncompatible: false,
                        StatusCode: "ffmpeg_fresh_within_window",
                        ExpectedSha256: normalizedExpectedSha);
                }
            }
        }

        if (kind == ExternalToolKind.YtDlp && string.Equals(channelKey, "sabr", StringComparison.OrdinalIgnoreCase))
        {
            string? sabrInstalledChannel = manifest?.Channel;
            bool sabrChannelChanged = !string.IsNullOrWhiteSpace(sabrInstalledChannel)
                && !string.Equals(sabrInstalledChannel, channelKey, StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(normalizedExpectedSha))
            {
                bool shaMatches = !string.IsNullOrWhiteSpace(localExeSha)
                    && string.Equals(localExeSha, normalizedExpectedSha, StringComparison.OrdinalIgnoreCase);
                bool sabrUpdateAvailable = (!shaMatches || sabrChannelChanged) && !string.IsNullOrWhiteSpace(dlUrl);
                string? displayLatest = shaMatches && !string.IsNullOrWhiteSpace(currentVer)
                    ? currentVer
                    : latestVersion;

                return new ToolReleaseCheckResult(
                    kind,
                    channelKey,
                    currentVer,
                    displayLatest,
                    sabrUpdateAvailable,
                    dlUrl,
                    htmlUrl,
                    RateLimited: false,
                    RateLimitResetSeconds: null,
                    fromCache,
                    checkedAt,
                    LatestIncompatible: false,
                    StatusCode: statusCode,
                    ExpectedSha256: normalizedExpectedSha);
            }
        }

        string? installedChannel = kind == ExternalToolKind.YtDlp ? manifest?.Channel : null;
        bool channelChanged = kind == ExternalToolKind.YtDlp
            && !string.IsNullOrWhiteSpace(installedChannel)
            && !string.Equals(installedChannel, channelKey, StringComparison.OrdinalIgnoreCase);

        bool updateAvailable = (IsToolUpdateAvailable(kind, currentVer, latestVersion) || channelChanged)
            && !string.IsNullOrWhiteSpace(dlUrl);

        return new ToolReleaseCheckResult(
            kind,
            channelKey,
            currentVer,
            latestVersion,
            updateAvailable,
            dlUrl,
            htmlUrl,
            RateLimited: false,
            RateLimitResetSeconds: null,
            fromCache,
            checkedAt,
            LatestIncompatible: false,
            StatusCode: statusCode,
            ExpectedSha256: normalizedExpectedSha);
    }

    private string? TryGetMirrorMetadataUrl(ExternalToolKind kind, YtDlpChannelKind channel)
    {
        string baseUrl = MirrorBaseUrl.TrimEnd('/');
        return kind switch
        {
            ExternalToolKind.YtDlp when channel == YtDlpChannelKind.Sabr => null,
            ExternalToolKind.YtDlp => $"{baseUrl}/updates/components/yt-dlp?channel={channel.ToString().ToLowerInvariant()}",
            ExternalToolKind.Ffmpeg => $"{baseUrl}/updates/components/ffmpeg?channel=stable",
            ExternalToolKind.Deno => $"{baseUrl}/updates/components/deno?channel=stable",
            ExternalToolKind.AtomicParsley => $"{baseUrl}/updates/components/atomicparsley?channel=stable",
            _ => null,
        };
    }

    private async Task<ToolReleaseCheckResult> CheckYtDlpSabrReleaseAsync(
        string owner,
        string repo,
        string channelKey,
        string cacheKey,
        string? currentVer,
        string? localExeSha,
        ReleaseCacheStore cache,
        CancellationToken ct)
    {
        string apiUrl = $"{GitHubApiBaseUrl.TrimEnd('/')}/repos/{owner}/{repo}/releases?per_page=30";
        cache.Entries.TryGetValue(cacheKey, out CachedReleaseEntry? prev);

        _observability?.Log(TraceLogLevel.Info, "toolchain.check", $"Checking SABR prereleases at {apiUrl}");

        HttpClient http = AcquireHttpClient(TimeSpan.FromSeconds(25), out bool ownsClient);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            if (prev is not null && !string.IsNullOrWhiteSpace(prev.ETag))
            {
                req.Headers.IfNoneMatch.ParseAdd(prev.ETag);
            }

            using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotModified && prev is not null)
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                cache.Entries[cacheKey] = prev with { CheckedAtUtc = now };
                SaveReleaseCache(cache);
                return BuildToolReleaseResult(
                    ExternalToolKind.YtDlp,
                    channelKey,
                    currentVer,
                    prev.LatestTag,
                    prev.AssetDownloadUrl,
                    prev.HtmlUrl,
                    prev.ExpectedSha256,
                    rateLimited: false,
                    rateLimitResetSeconds: null,
                    fromCache: true,
                    now,
                    ffprobeHealthy: true,
                    localExeSha: localExeSha);
            }

            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                int? resetSec = TryParseRateLimitResetSeconds(resp.Headers);
                return BuildToolReleaseResult(
                    ExternalToolKind.YtDlp,
                    channelKey,
                    currentVer,
                    prev?.LatestTag,
                    prev?.AssetDownloadUrl,
                    prev?.HtmlUrl,
                    prev?.ExpectedSha256,
                    rateLimited: true,
                    rateLimitResetSeconds: resetSec,
                    fromCache: prev is not null,
                    DateTimeOffset.UtcNow,
                    ffprobeHealthy: true,
                    localExeSha: localExeSha);
            }

            resp.EnsureSuccessStatusCode();
            using JsonDocument doc = await JsonDocument.ParseAsync(
                await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);

            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Expected JSON array from SABR /releases endpoint.");
            }

            var candidates = new List<SabrReleaseCandidate>();
            var fallbackSlots = new List<SabrReleaseCandidate>();

            foreach (JsonElement releaseEl in doc.RootElement.EnumerateArray())
            {
                bool isDraft = releaseEl.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True;
                if (isDraft)
                {
                    continue;
                }

                string? exeUrl = FindMatchingAssetUrl(ExternalToolKind.YtDlp, releaseEl, out string? assetDigest, out string? shaSumsUrl, out _);
                if (string.IsNullOrWhiteSpace(exeUrl))
                {
                    continue;
                }

                string? rawTag = releaseEl.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString()?.Trim() : null;
                string? releaseName = releaseEl.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString()?.Trim() : null;
                string? htmlUrl = releaseEl.TryGetProperty("html_url", out JsonElement htmlEl) ? htmlEl.GetString() : null;
                DateTimeOffset publishedAt = releaseEl.TryGetProperty("published_at", out JsonElement pubEl)
                    && DateTimeOffset.TryParse(pubEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsedPub)
                    ? parsedPub
                    : DateTimeOffset.MinValue;

                string? buildInfoUrl = FindNamedAssetUrl(releaseEl, "BUILD_INFO.json");
                fallbackSlots.Add(new SabrReleaseCandidate(
                    Version: rawTag ?? releaseName,
                    RawTag: rawTag,
                    DownloadUrl: exeUrl,
                    HtmlUrl: htmlUrl,
                    ExpectedSha256: assetDigest,
                    ChecksumFileUrl: shaSumsUrl,
                    BuildTimeUtc: publishedAt));

                if (!string.IsNullOrWhiteSpace(buildInfoUrl) && candidates.Count < 8)
                {
                    SabrReleaseCandidate? parsed = await TryFetchSabrBuildInfoCandidateAsync(
                        http,
                        owner,
                        repo,
                        buildInfoUrl,
                        rawTag,
                        exeUrl,
                        htmlUrl,
                        assetDigest,
                        shaSumsUrl,
                        publishedAt,
                        ct).ConfigureAwait(false);
                    if (parsed is not null)
                    {
                        candidates.Add(parsed);
                    }
                }
            }

            SabrReleaseCandidate? chosen = candidates
                .OrderByDescending(c => c.BuildTimeUtc)
                .FirstOrDefault()
                ?? fallbackSlots.OrderByDescending(c => c.BuildTimeUtc).FirstOrDefault();

            if (chosen is null)
            {
                throw new InvalidDataException($"No matching Windows x64 SABR yt-dlp release found in {owner}/{repo}.");
            }

            string? expectedSha = chosen.ExpectedSha256;
            if (string.IsNullOrWhiteSpace(expectedSha) && !string.IsNullOrWhiteSpace(chosen.ChecksumFileUrl))
            {
                expectedSha = await TryFetchAssetSha256FromChecksumFileAsync(
                    http,
                    ExternalToolKind.YtDlp,
                    chosen.ChecksumFileUrl,
                    "yt-dlp.exe",
                    ct).ConfigureAwait(false);
            }

            string? etag = resp.Headers.ETag?.ToString();
            DateTimeOffset checkedAt = DateTimeOffset.UtcNow;
            cache.Entries[cacheKey] = new CachedReleaseEntry(
                chosen.Version,
                chosen.DownloadUrl,
                chosen.HtmlUrl,
                etag,
                checkedAt,
                chosen.RawTag,
                expectedSha);
            SaveReleaseCache(cache);

            _observability?.Log(
                TraceLogLevel.Info,
                "toolchain.check",
                $"SABR release selected: tag={chosen.RawTag ?? "none"}, ver={chosen.Version ?? "none"}, sha={expectedSha?[..12] ?? "none"}, localSha={localExeSha?[..12] ?? "none"}");

            return BuildToolReleaseResult(
                ExternalToolKind.YtDlp,
                channelKey,
                currentVer,
                chosen.Version,
                chosen.DownloadUrl,
                chosen.HtmlUrl,
                expectedSha,
                rateLimited: false,
                rateLimitResetSeconds: null,
                fromCache: false,
                checkedAt,
                ffprobeHealthy: true,
                localExeSha: localExeSha);
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    private async Task<SabrReleaseCandidate?> TryFetchSabrBuildInfoCandidateAsync(
        HttpClient http,
        string owner,
        string repo,
        string buildInfoUrl,
        string? rawTag,
        string exeUrl,
        string? htmlUrl,
        string? assetDigest,
        string? shaSumsUrl,
        DateTimeOffset publishedAt,
        CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage infoResp = await http.GetAsync(buildInfoUrl, ct).ConfigureAwait(false);
            if (!infoResp.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument infoDoc = await JsonDocument.ParseAsync(
                await infoResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);

            JsonElement root = infoDoc.RootElement;
            string expectedRepo = $"{owner}/{repo}";
            if (root.TryGetProperty("release_repository", out JsonElement repoEl)
                && repoEl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(repoEl.GetString())
                && !string.Equals(repoEl.GetString()?.Trim(), expectedRepo, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (root.TryGetProperty("architecture", out JsonElement archEl)
                && archEl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(archEl.GetString())
                && !string.Equals(archEl.GetString()?.Trim(), "Windows x64", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (root.TryGetProperty("variant", out JsonElement varEl)
                && varEl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(varEl.GetString())
                && !string.Equals(varEl.GetString()?.Trim(), "sabr-test", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string? exeSha = root.TryGetProperty("exe_sha256", out JsonElement shaEl)
                ? NormalizeSha256OrNull(shaEl.GetString())
                : null;
            if (!string.IsNullOrWhiteSpace(exeSha)
                && !string.IsNullOrWhiteSpace(assetDigest)
                && !string.Equals(exeSha, assetDigest, StringComparison.OrdinalIgnoreCase))
            {
                _observability?.Log(TraceLogLevel.Warning, "toolchain.sabr", $"BUILD_INFO.json exe_sha256 disagrees with asset digest for {rawTag}; skipping release.");
                return null;
            }

            DateTimeOffset buildTime = root.TryGetProperty("build_time_utc", out JsonElement btEl)
                && DateTimeOffset.TryParse(btEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsedBt)
                ? parsedBt
                : publishedAt;

            string? tag = root.TryGetProperty("tag", out JsonElement tagEl) && !string.IsNullOrWhiteSpace(tagEl.GetString())
                ? tagEl.GetString()!.Trim()
                : rawTag;
            string? version = root.TryGetProperty("version", out JsonElement verEl) && !string.IsNullOrWhiteSpace(verEl.GetString())
                ? verEl.GetString()!.Trim()
                : tag;

            return new SabrReleaseCandidate(
                Version: version,
                RawTag: tag,
                DownloadUrl: exeUrl,
                HtmlUrl: htmlUrl,
                ExpectedSha256: exeSha ?? assetDigest,
                ChecksumFileUrl: shaSumsUrl,
                BuildTimeUtc: buildTime);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<ToolReleaseCheckResult?> TryCheckViaMirrorAsync(
        HttpClient http,
        ExternalToolKind kind,
        string channelKey,
        string owner,
        string repo,
        string cacheKey,
        string mirrorUrl,
        string? currentVer,
        bool ffprobeHealthy,
        string? localExeSha,
        ReleaseCacheStore cache,
        CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage resp = await http.GetAsync(mirrorUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument doc = await JsonDocument.ParseAsync(
                await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);

            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("schema_version", out JsonElement schemaEl)
                && schemaEl.ValueKind == JsonValueKind.Number
                && schemaEl.TryGetInt32(out int schemaVer)
                && schemaVer != 1)
            {
                return null;
            }

            if (!root.TryGetProperty("generated_at", out JsonElement genEl)
                || genEl.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(genEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset generatedAt))
            {
                return null;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (generatedAt < now.AddHours(-24) || generatedAt > now.AddMinutes(5))
            {
                _observability?.Log(TraceLogLevel.Warning, "toolchain.mirror", $"Rejected mirror response for {kind}: generated_at={generatedAt:O} outside [-24h, +5m] window.");
                return null;
            }

            string expectedRepo = $"{owner}/{repo}";
            if (!root.TryGetProperty("repository", out JsonElement repoEl)
                || repoEl.ValueKind != JsonValueKind.String
                || !string.Equals(repoEl.GetString()?.Trim(), expectedRepo, StringComparison.OrdinalIgnoreCase))
            {
                _observability?.Log(TraceLogLevel.Warning, "toolchain.mirror", $"Rejected mirror response for {kind}: repository mismatch.");
                return null;
            }

            string? rawTag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(rawTag))
            {
                return null;
            }

            string? releaseName = root.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;
            string? htmlUrl = root.TryGetProperty("html_url", out JsonElement htmlEl) && htmlEl.ValueKind == JsonValueKind.String
                ? htmlEl.GetString()
                : $"{GitHubDownloadBaseUrl.TrimEnd('/')}/{owner}/{repo}/releases/tag/{Uri.EscapeDataString(rawTag)}";

            string? matchedUrl = FindMatchingAssetUrl(kind, root, out string? expectedSha, out _, out string? matchedAssetName);
            if (string.IsNullOrWhiteSpace(matchedUrl) || string.IsNullOrWhiteSpace(matchedAssetName))
            {
                return null;
            }

            // Security: Reconstruct official GitHub download URL rather than trusting arbitrary mirror asset URLs.
            string reconstructedDlUrl =
                $"{GitHubDownloadBaseUrl.TrimEnd('/')}/{owner}/{repo}/releases/download/{Uri.EscapeDataString(rawTag)}/{Uri.EscapeDataString(matchedAssetName)}";
            string? latestVersion = NormalizeRemoteVersion(kind, rawTag, releaseName);

            cache.Entries[cacheKey] = new CachedReleaseEntry(
                latestVersion,
                reconstructedDlUrl,
                htmlUrl,
                ETag: null,
                CheckedAtUtc: now,
                RawTag: rawTag,
                ExpectedSha256: expectedSha);
            SaveReleaseCache(cache);

            return BuildToolReleaseResult(
                kind,
                channelKey,
                currentVer,
                latestVersion,
                reconstructedDlUrl,
                htmlUrl,
                expectedSha,
                rateLimited: false,
                rateLimitResetSeconds: null,
                fromCache: false,
                now,
                ffprobeHealthy,
                localExeSha);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _observability?.Log(TraceLogLevel.Warning, "toolchain.mirror", $"Mirror failover failed for {kind}: {ex.Message}");
            return null;
        }
    }

    private async Task<(string Ver, string Tag, string Url, string? Sha)?> TryResolvePotReleaseByTagAsync(
        string targetVersionTag,
        CancellationToken ct)
    {
        string normalized = targetVersionTag.Trim().TrimStart('v', 'V');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        string[] candidates = [normalized, $"v{normalized}"];
        HttpClient http = AcquireHttpClient(TimeSpan.FromSeconds(20), out bool ownsClient);
        try
        {
            foreach (string candidate in candidates)
            {
                string tagUrl = $"https://api.github.com/repos/Brainicism/bgutil-ytdlp-pot-provider/releases/tags/{Uri.EscapeDataString(candidate)}";
                try
                {
                    using HttpResponseMessage resp = await http.GetAsync(tagUrl, ct).ConfigureAwait(false);
                    if (resp.StatusCode == HttpStatusCode.NotFound || !resp.IsSuccessStatusCode)
                    {
                        continue;
                    }

                    using JsonDocument doc = await JsonDocument.ParseAsync(
                        await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                        cancellationToken: ct).ConfigureAwait(false);

                    JsonElement root = doc.RootElement;
                    string? rawTag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : candidate;
                    (string latestVer, string? resolvedRawTag, string dlUrl, string? sha) = ParsePotReleaseResponse(root, rawTag);
                    return (latestVer, resolvedRawTag ?? candidate, dlUrl, sha);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Fall through to try next tag format or /releases/latest fallback.
                }
            }

            return null;
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    private static (string LatestVersion, string? RawTag, string DownloadUrl, string? ExpectedSha) ParsePotReleaseResponse(
        JsonElement root,
        string? rawTag)
    {
        bool isDraft = root.TryGetProperty("draft", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.True;
        bool isPre = root.TryGetProperty("prerelease", out JsonElement pEl) && pEl.ValueKind == JsonValueKind.True;
        if (isDraft || isPre || string.IsNullOrWhiteSpace(rawTag))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotMetadataInvalid, "Invalid or non-stable upstream pot-provider release.");
        }

        string cleanedVersion = rawTag.Trim().TrimStart('v', 'V');
        if (!StrictPotTagRegex().IsMatch(cleanedVersion))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotMetadataInvalid, $"Invalid upstream pot-provider tag '{rawTag}'.");
        }

        List<(string Url, long Size, string? Sha)> matched = [];
        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                if (!string.Equals(name, PotBundleManager.PluginArchiveFileName, StringComparison.Ordinal))
                {
                    continue;
                }

                string? url = asset.TryGetProperty("browser_download_url", out JsonElement uEl) ? uEl.GetString() : null;
                long size = asset.TryGetProperty("size", out JsonElement sEl) && sEl.TryGetInt64(out long sv) ? sv : 0;
                string? sha = TryExtractAssetSha256(asset);
                if (!string.IsNullOrWhiteSpace(url) && size is > 0 and <= MaxPotPluginAssetBytes)
                {
                    matched.Add((url, size, sha));
                }
            }
        }

        if (matched.Count != 1)
        {
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotMetadataInvalid,
                $"Expected exactly 1 valid {PotBundleManager.PluginArchiveFileName} asset in release {rawTag}.");
        }

        return (cleanedVersion, rawTag.Trim(), matched[0].Url, matched[0].Sha);
    }

    private static string? FindMatchingAssetUrl(
        ExternalToolKind kind,
        JsonElement root,
        out string? expectedSha,
        out string? checksumAssetUrl,
        out string? matchedAssetName)
    {
        expectedSha = null;
        checksumAssetUrl = null;
        matchedAssetName = null;
        string? matchedUrl = null;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                string? url = asset.TryGetProperty("browser_download_url", out JsonElement urlEl) ? urlEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }

                if (checksumAssetUrl is null
                    && (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("checksums.sha256", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("SHA2-256SUMS", StringComparison.OrdinalIgnoreCase)))
                {
                    checksumAssetUrl = url;
                }

                if (matchedUrl is null && MatchesReleaseAsset(kind, name))
                {
                    matchedUrl = url;
                    matchedAssetName = name;
                    expectedSha = TryExtractAssetSha256(asset);
                }
            }
        }

        return matchedUrl;
    }

    private static string? FindNamedAssetUrl(JsonElement root, string assetName)
    {
        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                if (string.Equals(name, assetName, StringComparison.OrdinalIgnoreCase)
                    && asset.TryGetProperty("browser_download_url", out JsonElement urlEl))
                {
                    return urlEl.GetString();
                }
            }
        }

        return null;
    }

    private static async Task<string?> TryFetchAssetSha256FromChecksumFileAsync(
        HttpClient http,
        ExternalToolKind kind,
        string checksumUrl,
        string? targetAssetName,
        CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage resp = await http.GetAsync(checksumUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string expectedName = !string.IsNullOrWhiteSpace(targetAssetName)
                ? targetAssetName
                : GetExpectedExecutableName(kind);

            foreach (string rawLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string[] parts = rawLine.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    continue;
                }

                string? hash = NormalizeSha256OrNull(parts[0]);
                if (hash is null)
                {
                    continue;
                }

                string fileToken = parts[^1].TrimStart('*');
                if (string.Equals(Path.GetFileName(fileToken), expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    return hash;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Checksum file is best-effort supplemental metadata.
        }

        return null;
    }

    private ComponentHttpDownloader CreateDownloader() =>
        new(
            (timeout, allowAutoRedirect) =>
            {
                HttpClient client = AcquireHttpClient(timeout, out bool ownsClient, allowAutoRedirect);
                return (client, ownsClient);
            },
            _observability,
            AllowLoopbackDownloadsForTesting,
            DownloadStallTimeout);

    private void EmitDownloadProgress(ToolDownloadProgressPayload payload)
    {
        try
        {
            DownloadProgressChanged?.Invoke(payload);
        }
        catch
        {
            // Best-effort UI progress dispatch.
        }
    }

    private static string? NormalizeSha256OrNull(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string cleaned = raw.Trim();
        const string prefix = "sha256:";
        if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[prefix.Length..].Trim();
        }

        if (cleaned.Length != 64)
        {
            return null;
        }

        foreach (char c in cleaned)
        {
            if (!Uri.IsHexDigit(c))
            {
                return null;
            }
        }

        return cleaned.ToLowerInvariant();
    }

    private static string? TryExtractAssetSha256(JsonElement asset)
    {
        if (!asset.TryGetProperty("digest", out JsonElement dEl) || dEl.GetString() is not { } raw)
        {
            return null;
        }

        return NormalizeSha256OrNull(raw);
    }

    private async Task<ToolStatusRecord> ProbeBinaryAsync(
        ExternalToolKind kind,
        string executablePath,
        string[] args,
        CancellationToken ct)
    {
        string? pendingVersion = null;
        bool isInstalledTarget = string.Equals(
            Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(executablePath)),
            Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(GetToolExecutablePath(kind))),
            StringComparison.OrdinalIgnoreCase);

        if (isInstalledTarget && _pendingToolVersions.TryGetValue(kind, out string? pv))
        {
            pendingVersion = pv;
        }

        if (!File.Exists(executablePath))
        {
            return new ToolStatusRecord(
                kind,
                executablePath,
                false,
                null,
                false,
                "Binary not found",
                StatusCode: pendingVersion is not null ? "tool_pending_apply" : null,
                PendingVersion: pendingVersion);
        }

        try
        {
            string workingDir = Path.GetDirectoryName(executablePath) ?? _paths.ToolsRoot;
            ProcessRunResult res = ProcessRunnerOverride is not null
                ? await ProcessRunnerOverride(executablePath, args, workingDir, ct).ConfigureAwait(false)
                : await ManagedProcessRunner.RunStreamingAsync(
                    executablePath,
                    args,
                    workingDir,
                    _paths,
                    ct: ct).ConfigureAwait(false);

            string? firstLine = res.OutputLines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim();
            bool ok = res.ExitCode == 0 && !string.IsNullOrWhiteSpace(firstLine);
            string? parsedVer = ParseVersionLine(kind, firstLine);
            string? installedChannel = kind == ExternalToolKind.YtDlp
                ? TryReadToolManifest(Path.GetDirectoryName(executablePath))?.Channel
                : null;
            return new ToolStatusRecord(
                kind,
                executablePath,
                true,
                parsedVer,
                ok,
                ok ? null : $"Exit code {res.ExitCode}",
                StatusCode: pendingVersion is not null ? "tool_pending_apply" : null,
                PendingVersion: pendingVersion,
                Channel: installedChannel);
        }
        catch (Exception ex)
        {
            return new ToolStatusRecord(
                kind,
                executablePath,
                true,
                null,
                false,
                ex.Message,
                StatusCode: pendingVersion is not null ? "tool_pending_apply" : null,
                PendingVersion: pendingVersion);
        }
    }

    private static ToolInstallManifest? TryReadToolManifest(string? toolDir)
    {
        if (string.IsNullOrWhiteSpace(toolDir))
        {
            return null;
        }

        string manifestPath = Path.Combine(toolDir, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            JsonElement root = doc.RootElement;
            string? version = root.TryGetProperty("version", out JsonElement vEl) && vEl.ValueKind == JsonValueKind.String
                ? vEl.GetString()?.Trim()
                : null;
            string? channel = root.TryGetProperty("channel", out JsonElement cEl) && cEl.ValueKind == JsonValueKind.String
                ? cEl.GetString()?.Trim().ToLowerInvariant()
                : null;
            string? packageSha256 = root.TryGetProperty("packageSha256", out JsonElement sEl) && sEl.ValueKind == JsonValueKind.String
                ? NormalizeSha256OrNull(sEl.GetString())
                : null;
            DateTimeOffset? installedAtUtc = root.TryGetProperty("installedAtUtc", out JsonElement dEl)
                && dEl.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(dEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsedAt)
                ? parsedAt
                : null;

            return new ToolInstallManifest(
                string.IsNullOrWhiteSpace(version) ? null : version,
                string.IsNullOrWhiteSpace(channel) ? null : channel,
                packageSha256,
                installedAtUtc);
        }
        catch
        {
            return null;
        }
    }

    private static void WriteToolManifest(
        string toolDir,
        string? version,
        string channelKey,
        string? packageSha256 = null,
        DateTimeOffset? installedAtUtc = null)
    {
        try
        {
            Directory.CreateDirectory(toolDir);
            string manifestPath = Path.Combine(toolDir, "manifest.json");
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                if (!string.IsNullOrWhiteSpace(version))
                {
                    writer.WriteString("version", version);
                }
                writer.WriteString("channel", channelKey);
                if (!string.IsNullOrWhiteSpace(packageSha256))
                {
                    writer.WriteString("packageSha256", packageSha256.ToLowerInvariant());
                }
                if (installedAtUtc is { } ts)
                {
                    writer.WriteString("installedAtUtc", ts.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                }
                writer.WriteEndObject();
            }
            File.WriteAllBytes(manifestPath, ms.ToArray());
        }
        catch
        {
            // Best-effort manifest write.
        }
    }

    private string GetToolDirectory(ExternalToolKind kind) => kind switch
    {
        ExternalToolKind.YtDlp => Path.Combine(_paths.ToolsRoot, "yt-dlp"),
        ExternalToolKind.Ffmpeg or ExternalToolKind.Ffprobe => Path.Combine(_paths.ToolsRoot, "ffmpeg"),
        ExternalToolKind.Deno => Path.Combine(_paths.ToolsRoot, "deno"),
        ExternalToolKind.AtomicParsley => Path.Combine(_paths.ToolsRoot, "atomicparsley"),
        ExternalToolKind.PotProvider => GetPotRootDir(),
        _ => _paths.ToolsRoot,
    };

    private string GetToolExecutablePath(ExternalToolKind kind) => kind switch
    {
        ExternalToolKind.YtDlp => GetYtDlpPath(),
        ExternalToolKind.Ffmpeg => GetFfmpegPath(),
        ExternalToolKind.Ffprobe => GetFfprobePath(),
        ExternalToolKind.Deno => GetDenoPath(),
        ExternalToolKind.AtomicParsley => GetAtomicParsleyPath(),
        ExternalToolKind.PotProvider => Path.Combine(AppPaths.StripExtendedLengthPrefix(GetPotServerDir()), "src", "main.ts"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string GetExpectedExecutableName(ExternalToolKind kind) => kind switch
    {
        ExternalToolKind.YtDlp => "yt-dlp.exe",
        ExternalToolKind.Ffmpeg => "ffmpeg.exe",
        ExternalToolKind.Ffprobe => "ffprobe.exe",
        ExternalToolKind.Deno => "deno.exe",
        ExternalToolKind.AtomicParsley => "AtomicParsley.exe",
        ExternalToolKind.PotProvider => "main.ts",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string GetVersionFlag(ExternalToolKind kind) =>
        kind is ExternalToolKind.YtDlp or ExternalToolKind.Deno or ExternalToolKind.AtomicParsley
            ? "--version"
            : "-version";

    public static string? ParseVersionLine(ExternalToolKind kind, string? firstLine)
    {
        if (string.IsNullOrWhiteSpace(firstLine))
        {
            return null;
        }

        if (kind == ExternalToolKind.Deno && firstLine.StartsWith("deno ", StringComparison.OrdinalIgnoreCase))
        {
            return firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault();
        }

        if (kind is ExternalToolKind.Ffmpeg or ExternalToolKind.Ffprobe)
        {
            string[] parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 3 ? parts[2] : firstLine;
        }

        if (kind == ExternalToolKind.AtomicParsley)
        {
            Match match = AtomicParsleyVersionRegex().Match(firstLine);
            return match.Success ? match.Groups[1].Value : firstLine;
        }

        return firstLine;
    }

    public static bool IsToolUpdateAvailable(ExternalToolKind kind, string? current, string? latest)
    {
        if (string.IsNullOrWhiteSpace(latest))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(current))
        {
            return true;
        }

        if (kind == ExternalToolKind.Ffmpeg)
        {
            Match curDate = FfmpegBuildDateRegex().Match(current);
            Match latDate = FfmpegRemoteDateRegex().Match(latest);
            if (curDate.Success
                && latDate.Success
                && !current.Contains("gyan.dev", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(curDate.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int curInt)
                && int.TryParse(latDate.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int latInt))
            {
                return latInt > curInt;
            }

            return false;
        }
        else if (kind is ExternalToolKind.Deno or ExternalToolKind.AtomicParsley or ExternalToolKind.PotProvider)
        {
            if (TryParseNumericTuple(current, out long[] curTuple)
                && TryParseNumericTuple(latest, out long[] latTuple))
            {
                return CompareVersionTuples(latTuple, curTuple) > 0;
            }
        }

        return !string.Equals(current.Trim().TrimStart('v', 'V'), latest.Trim().TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase);
    }

    private static (string Owner, string Repo, string ChannelKey, string CacheKey) ResolveReleaseTarget(
        ExternalToolKind kind,
        YtDlpChannelKind channel,
        YouTubeSabrPolicy? sabrPolicy = null) => kind switch
    {
        ExternalToolKind.YtDlp => ResolveYtDlpTarget(channel, sabrPolicy),
        ExternalToolKind.Deno => ("denoland", "deno", "stable", "deno:stable"),
        ExternalToolKind.Ffmpeg => ("yt-dlp", "FFmpeg-Builds", "stable", "ffmpeg:stable"),
        ExternalToolKind.AtomicParsley => ("wez", "atomicparsley", "stable", "atomic_parsley:stable"),
        ExternalToolKind.PotProvider => ("Brainicism", "bgutil-ytdlp-pot-provider", "stable", "pot_provider:stable"),
        _ => throw new NotSupportedException($"Online release check is not supported for tool '{kind}'."),
    };

    private static (string Owner, string Repo, string ChannelKey, string CacheKey) ResolveYtDlpTarget(
        YtDlpChannelKind channel,
        YouTubeSabrPolicy? sabrPolicy = null)
    {
        (string owner, string repo) = ResolveYtDlpRepository(channel, sabrPolicy);
        string channelKey = channel.ToString().ToLowerInvariant();
        return (owner, repo, channelKey, $"yt_dlp:{channelKey}");
    }

    private static string? NormalizeRemoteVersion(ExternalToolKind kind, string? rawTag, string? releaseName) => kind switch
    {
        ExternalToolKind.Deno => rawTag?.Trim().TrimStart('v', 'V'),
        ExternalToolKind.Ffmpeg => !string.IsNullOrWhiteSpace(releaseName) && IsoDateRegex().Match(releaseName) is { Success: true } m
            ? $"{m.Groups[1].Value}{m.Groups[2].Value}{m.Groups[3].Value}"
            : rawTag?.Trim(),
        ExternalToolKind.AtomicParsley => !string.IsNullOrWhiteSpace(rawTag) && AtomicParsleyVersionRegex().Match(rawTag) is { Success: true } ap
            ? ap.Groups[1].Value
            : rawTag?.Trim().TrimStart('v', 'V'),
        _ => rawTag?.Trim(),
    };

    private static bool MatchesReleaseAsset(ExternalToolKind kind, string assetName) => kind switch
    {
        ExternalToolKind.YtDlp => string.Equals(assetName, "yt-dlp.exe", StringComparison.OrdinalIgnoreCase),
        ExternalToolKind.Deno => string.Equals(assetName, "deno-x86_64-pc-windows-msvc.zip", StringComparison.OrdinalIgnoreCase),
        ExternalToolKind.Ffmpeg => assetName.Contains("win64-gpl", StringComparison.OrdinalIgnoreCase)
            && assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            && !assetName.Contains("shared", StringComparison.OrdinalIgnoreCase),
        ExternalToolKind.AtomicParsley => assetName.Contains("windows", StringComparison.OrdinalIgnoreCase)
            && assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
        ExternalToolKind.PotProvider => string.Equals(assetName, PotBundleManager.PluginArchiveFileName, StringComparison.Ordinal),
        _ => false,
    };

    private static bool TryParseNumericTuple(string raw, out long[] tuple)
    {
        string cleaned = raw.Trim().TrimStart('v', 'V', 'n', 'N');
        Match m = LeadingVersionTupleRegex().Match(cleaned);
        if (!m.Success)
        {
            tuple = [];
            return false;
        }

        string[] parts = m.Groups[1].Value.Split('.', StringSplitOptions.RemoveEmptyEntries);
        tuple = new long[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out tuple[i]))
            {
                tuple = [];
                return false;
            }
        }

        return tuple.Length > 0;
    }

    private static int CompareVersionTuples(long[] left, long[] right)
    {
        int maxLen = Math.Max(left.Length, right.Length);
        for (int i = 0; i < maxLen; i++)
        {
            long l = i < left.Length ? left[i] : 0;
            long r = i < right.Length ? right[i] : 0;
            int cmp = l.CompareTo(r);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        return 0;
    }

    private static void ValidatePeHeader(string exePath)
    {
        byte[] header = new byte[2];
        using FileStream fs = File.OpenRead(exePath);
        if (fs.Read(header, 0, 2) != 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
        {
            throw new InvalidDataException($"File is not a valid Windows PE executable: {exePath}");
        }
    }

    private static int? TryParseRateLimitResetSeconds(HttpResponseHeaders headers)
    {
        if (headers.TryGetValues("X-RateLimit-Reset", out IEnumerable<string>? values)
            && long.TryParse(values.FirstOrDefault(), CultureInfo.InvariantCulture, out long epoch))
        {
            long delta = epoch - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return (int)Math.Max(0, delta);
        }

        return null;
    }

    private static async Task<string> ComputeFileSha256HexAsync(string path, CancellationToken ct)
    {
        await using FileStream fs = File.OpenRead(path);
        byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private ReleaseCacheStore LoadReleaseCache()
    {
        if (File.Exists(_paths.UpdateCacheFilePath))
        {
            try
            {
                string json = File.ReadAllText(_paths.UpdateCacheFilePath, Utf8NoBom);
                ReleaseCacheStore? loaded = JsonSerializer.Deserialize<ReleaseCacheStore>(json, CacheJsonOpts);
                if (loaded is not null)
                {
                    return loaded;
                }
            }
            catch
            {
                // Ignore corrupt cache and start fresh.
            }
        }

        return new ReleaseCacheStore(new Dictionary<string, CachedReleaseEntry>(StringComparer.OrdinalIgnoreCase));
    }

    private void SaveReleaseCache(ReleaseCacheStore cache)
    {
        Directory.CreateDirectory(_paths.ConfigDir);
        string json = JsonSerializer.Serialize(cache, CacheJsonOpts);
        string tmp = _paths.UpdateCacheFilePath + ".tmp";
        File.WriteAllText(tmp, json, Utf8NoBom);
        File.Move(tmp, _paths.UpdateCacheFilePath, overwrite: true);
    }

    private static async Task WriteJournalAsync(string journalPath, string targetDir, string stagingDir, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(new { targetDir, stagingDir, utc = DateTimeOffset.UtcNow });
        await File.WriteAllTextAsync(journalPath, json, Utf8NoBom, ct).ConfigureAwait(false);
    }

    private static void DeleteFileQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }

    private HttpClient AcquireHttpClient(TimeSpan timeout, out bool ownsClient, bool allowAutoRedirect = true)
    {
        if (_injectedHttp is not null)
        {
            ownsClient = false;
            return _injectedHttp;
        }

        ownsClient = true;
        SocketsHttpHandler handler = ComponentHttpDownloader.CreateOwnedHandler(_settings?.GetSnapshot(), allowAutoRedirect);
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FluentYTDL/4.0 (+https://github.com/SakuraForgot/FluentYTDL)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    [GeneratedRegex(@"\b(\d{8}\.\d{6})\b", RegexOptions.CultureInvariant)]
    private static partial Regex AtomicParsleyVersionRegex();

    [GeneratedRegex(@"(\d{4})-(\d{2})-(\d{2})", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"(?:^|-)(\d{8})\b", RegexOptions.CultureInvariant)]
    private static partial Regex FfmpegBuildDateRegex();

    [GeneratedRegex(@"\b(\d{8})\b", RegexOptions.CultureInvariant)]
    private static partial Regex FfmpegRemoteDateRegex();

    [GeneratedRegex(@"^(\d+(?:\.\d+)*)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingVersionTupleRegex();

    [GeneratedRegex(@"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex StrictPotTagRegex();

    private sealed record CachedReleaseEntry(
        string? LatestTag,
        string? AssetDownloadUrl,
        string? HtmlUrl,
        string? ETag,
        DateTimeOffset CheckedAtUtc,
        string? RawTag = null,
        string? ExpectedSha256 = null);

    private sealed record ReleaseCacheStore(
        [property: JsonPropertyName("entries")] Dictionary<string, CachedReleaseEntry> Entries);

    private sealed record PotJournalEntry(
        string Name,
        string TargetPath,
        string BackupPath,
        bool Existed,
        bool IsDirectory);

    private sealed record PotInstallJournal(
        string TransactionDir,
        bool Committed,
        IReadOnlyList<PotJournalEntry> Entries);

    private sealed record ToolInstallManifest(
        string? Version,
        string? Channel,
        string? PackageSha256,
        DateTimeOffset? InstalledAtUtc);

    private sealed record SabrReleaseCandidate(
        string? Version,
        string? RawTag,
        string DownloadUrl,
        string? HtmlUrl,
        string? ExpectedSha256,
        string? ChecksumFileUrl,
        DateTimeOffset BuildTimeUtc);
}
