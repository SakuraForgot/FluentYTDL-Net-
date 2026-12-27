using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
/// Discovers, probes and installs the external tools, enforces Deno [2.9.7, 3.0.0) bounds, validates
/// lockstep POT server+plugin bundles, and executes idle-gated 3-item atomic POT transactions.
/// </summary>
public sealed class ToolchainManager
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions CacheJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly AppPaths _paths;
    private readonly SettingsService? _settings;
    private readonly ToolPaths _toolPaths;
    private readonly ToolHttpClients _httpClients;
    private readonly ToolReleaseCache _releaseCache;
    private readonly ToolReleaseChecker _releaseChecker;
    private readonly ObservabilityService? _observability;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private readonly ConcurrentDictionary<(ExternalToolKind Kind, YtDlpChannelKind? Core), string> _pendingToolVersions = new();

    private PotSupervisor? _potSupervisor;
    private ComponentActivityCoordinator? _activityCoordinator;
    private Func<Task>? _onDeferredCommitCompleted;

    public event Action<ToolDownloadProgressPayload>? DownloadProgressChanged;

    /// <summary>A yt-dlp core was installed or replaced.</summary>
    public event Action? YtDlpCoreInstalled;

    public ToolchainManager(
        AppPaths paths,
        HttpClient? httpClient = null,
        SettingsService? settings = null,
        ObservabilityService? observability = null,
        YouTubeSabrPolicy? sabrPolicy = null)
    {
        _paths = paths;
        _observability = observability;
        _settings = settings;
        _toolPaths = new ToolPaths(paths);
        _httpClients = new ToolHttpClients(httpClient, settings);
        _releaseCache = new ToolReleaseCache(paths);
        _releaseChecker = new ToolReleaseChecker(
            _httpClients,
            _releaseCache,
            new SabrReleaseFinder(_httpClients, _releaseCache, observability),
            observability);
        SabrPolicy = sabrPolicy ?? YouTubeSabrPolicy.ExperimentalDefault;
        Cores = new YtDlpCores(
            _toolPaths,
            async (core, ct) =>
            {
                try
                {
                    await DownloadAndApplyToolUpdateAsync(ExternalToolKind.YtDlp, core, ct: ct).ConfigureAwait(false);
                }
                finally
                {
                    // Not awaited: the task that needs the core should go on right away.
                    _ = NotifyToolsChangedAsync();
                }
            },
            observability);
    }

    /// <summary>The yt-dlp builds on disk. Every yt-dlp run gets its program from here.</summary>
    public YtDlpCores Cores { get; }

    internal PotRuntimeHooks? Hooks { get; set; }

    public Func<string, IReadOnlyList<string>, string, CancellationToken, Task<ProcessRunResult>>? ProcessRunnerOverride { get; init; }

    public YouTubeSabrPolicy SabrPolicy { get; init; } = YouTubeSabrPolicy.ExperimentalDefault;

    public bool AllowLoopbackDownloadsForTesting { get; init; }

    public TimeSpan DownloadStallTimeout { get; init; } = ComponentHttpDownloader.DefaultStallTimeout;

    internal Task? PendingActivationTask { get; private set; }

    public string? PendingPotVersion { get; private set; }

    public string GetFfmpegPath() => _toolPaths.GetFfmpegPath();
    public string GetFfprobePath() => _toolPaths.GetFfprobePath();
    public string GetDenoPath() => _toolPaths.GetDenoPath();
    public string GetAtomicParsleyPath() => _toolPaths.GetAtomicParsleyPath();
    public string GetPotRootDir() => _toolPaths.GetPotRootDir();
    public string GetPotServerDir() => _toolPaths.GetPotServerDir();
    public string GetPotPluginDir() => _toolPaths.GetPotPluginDir();
    public string GetPotPluginPath() => _toolPaths.GetPotPluginPath();

    public void AttachPotRuntime(
        PotSupervisor potSupervisor,
        ComponentActivityCoordinator activityCoordinator,
        Func<Task>? onDeferredCommitCompleted = null)
    {
        _potSupervisor = potSupervisor;
        _activityCoordinator = activityCoordinator;
        _onDeferredCommitCompleted = onDeferredCommitCompleted;
    }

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
        Cores.MoveOldLayout();

        Task<ToolStatusRecord[]> ytDlpCores = Task.WhenAll(
            YtDlpCores.All.Select(core => ProbeBinaryAsync(ExternalToolKind.YtDlp, Cores.GetPath(core), ["--version"], ct)));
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
            .. await ytDlpCores.ConfigureAwait(false),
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
            && !ToolVersions.TryParseYtDlpFfmpegBuildDate(ffmpegStatus.Version, out _))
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
        ToolReleaseTarget target = ToolReleaseChecker.ResolveTarget(kind, channel, SabrPolicy);
        (string? currentVer, bool ffprobeHealthy, string? localExeSha) = await ProbeToolStateForCheckAsync(kind, channel, ct).ConfigureAwait(false);
        ToolReleaseLookup release = await _releaseChecker.LookUpAsync(kind, channel, target, SabrPolicy, forceRefresh, ct).ConfigureAwait(false);
        if (!release.FromCache)
        {
            _observability?.Log(
                TraceLogLevel.Info,
                "toolchain.check",
                $"{kind} installed={currentVer ?? "none"}, sha={localExeSha?[..12] ?? "none"}");
        }

        ToolStatusRecord? pot = kind == ExternalToolKind.PotProvider ? InspectPotBundle() : null;
        var installed = new InstalledToolState(
            pot is not null ? pot.Version : currentVer,
            ToolInstallManifest.TryRead(_toolPaths.GetDirectory(kind, channel)),
            PendingApply: _pendingToolVersions.ContainsKey(PendingKey(kind, channel))
                || (kind == ExternalToolKind.PotProvider && !string.IsNullOrWhiteSpace(PendingPotVersion)),
            ffprobeHealthy,
            localExeSha,
            pot?.StatusCode);
        return ToolUpdateDecision.Decide(kind, target.ChannelKey, release, installed);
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

        (_, _, string channelKey, string cacheKey) = ToolReleaseChecker.ResolveTarget(kind, channel, SabrPolicy);
        string? dlUrl = explicitDownloadUrl;
        string? expectedSha = ReleaseAssets.NormalizeSha256OrNull(explicitExpectedSha256);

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
            expectedSha ??= ReleaseAssets.NormalizeSha256OrNull(check.ExpectedSha256);
        }
        else if (string.IsNullOrWhiteSpace(expectedSha))
        {
            ReleaseCacheStore cache = _releaseCache.Load();
            if (cache.Entries.TryGetValue(cacheKey, out CachedReleaseEntry? cachedEntry)
                && string.Equals(cachedEntry.AssetDownloadUrl, dlUrl, StringComparison.Ordinal))
            {
                expectedSha = ReleaseAssets.NormalizeSha256OrNull(cachedEntry.ExpectedSha256);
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
            await CreateDownloader().DownloadFileAsync(kind, uri, stageFile, p => EmitDownloadProgress(p, channel), ct).ConfigureAwait(false);
            return await InstallToolInternalAsync(
                kind,
                channel,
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
    /// <param name="core">Which yt-dlp core the file replaces; not read for other tools.</param>
    public Task<ToolStatusRecord> ImportLocalToolAsync(
        ExternalToolKind kind,
        string sourcePackagePath,
        string? expectedSha256 = null,
        CancellationToken ct = default,
        YtDlpChannelKind core = YtDlpChannelKind.Stable) =>
        InstallToolInternalAsync(kind, core, sourcePackagePath, expectedSha256, manifestChannel: "local", ct);

    private async Task<ToolStatusRecord> InstallToolInternalAsync(
        ExternalToolKind kind,
        YtDlpChannelKind core,
        string sourcePackagePath,
        string? expectedSha256,
        string manifestChannel,
        CancellationToken ct)
    {
        if (!File.Exists(sourcePackagePath))
        {
            throw new FileNotFoundException("Tool source package not found.", sourcePackagePath);
        }

        string? normalizedExpected = ReleaseAssets.NormalizeSha256OrNull(expectedSha256);
        if (!string.IsNullOrWhiteSpace(expectedSha256) && string.IsNullOrWhiteSpace(normalizedExpected))
        {
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotHashMismatch,
                $"Invalid expected SHA-256 format: '{expectedSha256}'.");
        }

        EmitDownloadProgress(new ToolDownloadProgressPayload(kind, "verifying", 0, null, null, null), core);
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
        string targetDir = _toolPaths.GetDirectory(kind, core);
        bool transferredOwnership = false;

        try
        {
            Directory.CreateDirectory(stagingDir);
            Directory.CreateDirectory(targetDir);

            string ext = Path.GetExtension(sourcePackagePath).ToLowerInvariant();
            string primaryName = ToolPaths.GetExecutableName(kind);
            ToolStatusRecord stagedProbe;
            List<(string SourcePath, string DestPath)> stagedMoves = [];

            if (ext == ".exe")
            {
                ValidatePeHeader(sourcePackagePath);
                string stagedExe = Path.Combine(stagingDir, primaryName);
                File.Copy(sourcePackagePath, stagedExe, overwrite: true);

                stagedProbe = await ProbeBinaryAsync(kind, stagedExe, [ToolVersions.GetVersionFlag(kind)], ct).ConfigureAwait(false);
                if (!stagedProbe.Compatible)
                {
                    throw new InvalidOperationException($"Imported executable failed version probe: {stagedProbe.Note}");
                }

                ValidateDenoCompatibilityIfNeeded(kind, stagedProbe.Version);
                stagedMoves.Add((stagedExe, Path.Combine(targetDir, primaryName)));
            }
            else if (ext is ".zip" or ".7z")
            {
                EmitDownloadProgress(new ToolDownloadProgressPayload(kind, "extracting", 0, null, null, null), core);
                ExtractArchiveSafely(sourcePackagePath, stagingDir);
                string? locatedExe = Directory.EnumerateFiles(stagingDir, primaryName, SearchOption.AllDirectories).FirstOrDefault();
                if (locatedExe is null)
                {
                    throw new InvalidDataException($"Archive does not contain expected entry '{primaryName}'.");
                }

                ValidatePeHeader(locatedExe);
                stagedProbe = await ProbeBinaryAsync(kind, locatedExe, [ToolVersions.GetVersionFlag(kind)], ct).ConfigureAwait(false);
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
                        [ToolVersions.GetVersionFlag(ExternalToolKind.Ffprobe)],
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

            // A core that is not there yet cannot be in use, and the task that asked for it is waiting.
            bool replacesNothing = kind == ExternalToolKind.YtDlp && !Cores.IsInstalled(core);
            if (_activityCoordinator is not null && !replacesNothing)
            {
                IDisposable activationGate = _activityCoordinator.BeginExclusiveActivation(out Task waitForIdleTask);
                if (!waitForIdleTask.IsCompleted)
                {
                    string pendingLabel = !string.IsNullOrWhiteSpace(stagedProbe.Version)
                        ? stagedProbe.Version!
                        : manifestChannel;
                    _pendingToolVersions[PendingKey(kind, core)] = pendingLabel;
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
                                EmitDownloadProgress(new ToolDownloadProgressPayload(kind, "installing", 0, null, null, null), core);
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
                                _pendingToolVersions.TryRemove(PendingKey(kind, core), out _);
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

                        await NotifyToolsChangedAsync().ConfigureAwait(false);
                    });

                    Task? existingTask = PendingActivationTask;
                    PendingActivationTask = existingTask is { IsCompleted: false }
                        ? Task.WhenAll(existingTask, deferredTask)
                        : deferredTask;

                    string targetExe = Path.Combine(targetDir, primaryName);
                    ToolStatusRecord currentStatus = await ProbeBinaryAsync(kind, targetExe, [ToolVersions.GetVersionFlag(kind)], ct).ConfigureAwait(false);
                    return currentStatus with
                    {
                        StatusCode = "tool_pending_apply",
                        PendingVersion = pendingLabel,
                        Channel = kind == ExternalToolKind.YtDlp ? manifestChannel : currentStatus.Channel,
                    };
                }

                try
                {
                    EmitDownloadProgress(new ToolDownloadProgressPayload(kind, "installing", 0, null, null, null), core);
                    await CommitStagedToolFilesAsync(
                        kind,
                        targetDir,
                        stagingDir,
                        stagedMoves,
                        stagedProbe.Version,
                        manifestChannel,
                        actualPackageSha,
                        ct).ConfigureAwait(false);
                    return await ProbeBinaryAsync(kind, Path.Combine(targetDir, primaryName), [ToolVersions.GetVersionFlag(kind)], ct).ConfigureAwait(false);
                }
                finally
                {
                    activationGate.Dispose();
                }
            }

            EmitDownloadProgress(new ToolDownloadProgressPayload(kind, "installing", 0, null, null, null), core);
            await CommitStagedToolFilesAsync(
                kind,
                targetDir,
                stagingDir,
                stagedMoves,
                stagedProbe.Version,
                manifestChannel,
                actualPackageSha,
                ct).ConfigureAwait(false);
            return await ProbeBinaryAsync(kind, Path.Combine(targetDir, primaryName), [ToolVersions.GetVersionFlag(kind)], ct).ConfigureAwait(false);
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

    private async Task NotifyToolsChangedAsync()
    {
        try
        {
            await (_onDeferredCommitCompleted?.Invoke() ?? Task.CompletedTask).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort post-commit notification.
        }
    }

    private static (ExternalToolKind Kind, YtDlpChannelKind? Core) PendingKey(ExternalToolKind kind, YtDlpChannelKind? core) =>
        (kind, kind == ExternalToolKind.YtDlp ? core : null);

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

        if (kind == ExternalToolKind.YtDlp)
        {
            // yt-dlp may be a folder: its program only works with the files it came with.
            await YtDlpCores.ReplaceFolderAsync(Path.GetDirectoryName(stagedMoves[0].SourcePath)!, targetDir, ct).ConfigureAwait(false);
        }
        else
        {
            foreach ((string srcPath, string destPath) in stagedMoves)
            {
                File.Move(srcPath, destPath, overwrite: true);
            }
        }

        if (kind != ExternalToolKind.PotProvider)
        {
            ToolInstallManifest.Write(
                targetDir,
                installedVersion,
                kind == ExternalToolKind.YtDlp ? manifestChannel : "stable",
                packageSha256,
                DateTimeOffset.UtcNow);
        }

        DeleteFileQuietly(journalPath);

        if (kind == ExternalToolKind.YtDlp)
        {
            YtDlpCoreInstalled?.Invoke();
        }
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
            (string Ver, string Tag, string Url, string? Sha)? pinned = await _releaseChecker.TryResolvePotReleaseByTagAsync(targetVersionTag, ct).ConfigureAwait(false);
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

            ReleaseCacheStore cache = _releaseCache.Load();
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

        string sourceUrl = $"{ToolReleaseChecker.GitHubDownloadBaseUrl}/Brainicism/bgutil-ytdlp-pot-provider/archive/refs/tags/{rawTag}.zip";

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
                Cores.AnyPath(),
                candidatePotDir,
                candidatePluginRoot,
                version,
                ct).ConfigureAwait(false);
            return;
        }

        await PotBundleManager.RunOfflinePreAcceptanceAsync(
            GetDenoPath(),
            Cores.AnyPath(),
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
        YtDlpChannelKind core,
        CancellationToken ct)
    {
        if (kind == ExternalToolKind.PotProvider)
        {
            return (InspectPotBundle().Version, true, null);
        }

        Cores.MoveOldLayout();
        string currentExe = _toolPaths.GetExecutablePath(kind, core);
        ToolStatusRecord probe = await ProbeBinaryAsync(kind, currentExe, [ToolVersions.GetVersionFlag(kind)], ct).ConfigureAwait(false);

        bool ffprobeHealthy = true;
        if (kind == ExternalToolKind.Ffmpeg)
        {
            ToolStatusRecord ffprobe = await ProbeBinaryAsync(
                ExternalToolKind.Ffprobe,
                GetFfprobePath(),
                [ToolVersions.GetVersionFlag(ExternalToolKind.Ffprobe)],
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

    private ComponentHttpDownloader CreateDownloader() =>
        new(
            (timeout, allowAutoRedirect) =>
            {
                HttpClient client = _httpClients.Acquire(timeout, out bool ownsClient, allowAutoRedirect);
                return (client, ownsClient);
            },
            _observability,
            AllowLoopbackDownloadsForTesting,
            DownloadStallTimeout);

    private void EmitDownloadProgress(ToolDownloadProgressPayload payload, YtDlpChannelKind core)
    {
        if (payload.Kind == ExternalToolKind.YtDlp)
        {
            payload = payload with { YtDlpCore = core };
        }

        EmitDownloadProgress(payload);
    }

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

    private async Task<ToolStatusRecord> ProbeBinaryAsync(
        ExternalToolKind kind,
        string executablePath,
        string[] args,
        CancellationToken ct)
    {
        string? pendingVersion = null;
        YtDlpChannelKind? core = kind == ExternalToolKind.YtDlp ? Cores.CoreAt(executablePath) : null;
        bool isInstalledTarget = kind == ExternalToolKind.YtDlp
            ? core is not null
            : string.Equals(
                Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(executablePath)),
                Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(_toolPaths.GetExecutablePath(kind, default))),
                StringComparison.OrdinalIgnoreCase);

        if (isInstalledTarget && _pendingToolVersions.TryGetValue(PendingKey(kind, core), out string? pv))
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
                PendingVersion: pendingVersion,
                YtDlpCore: core);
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
            string? parsedVer = ToolVersions.ParseVersionLine(kind, firstLine);
            string? installedChannel = kind == ExternalToolKind.YtDlp
                ? ToolInstallManifest.TryRead(Path.GetDirectoryName(executablePath))?.Channel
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
                Channel: installedChannel,
                YtDlpCore: core);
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
                PendingVersion: pendingVersion,
                YtDlpCore: core);
        }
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

    private static async Task<string> ComputeFileSha256HexAsync(string path, CancellationToken ct)
    {
        await using FileStream fs = File.OpenRead(path);
        byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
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
}
