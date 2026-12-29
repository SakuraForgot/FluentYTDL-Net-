using System.Net.Http;
using FluentYTDL.Contracts.AppUpdate;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.AppUpdate;

/// <summary>
/// Updates of the program itself: looks once a day, announces a new version once, prepares it when the user asks, and
/// hands over to the updater when the user restarts. Finding, files and the updater's report are in their own classes.
/// </summary>
public sealed class AppUpdateCenter : IAsyncDisposable
{
    private static readonly TimeSpan CheckAgainAfter = TimeSpan.FromHours(24);

    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly AppUpdateHooks _hooks;
    private readonly ObservabilityService? _observability;
    private readonly AppReleaseFinder _finder;
    private readonly AppUpdateFiles _files;
    private readonly CancellationTokenSource _disposed = new();
    private readonly SemaphoreSlim _checking = new(1, 1);
    private readonly Lock _lock = new();
    private AppUpdateMemory _memory;
    private AppUpdateState _progress = new();
    private AppUpdateChannelKind _channel;
    private string? _skipped;
    private CancellationTokenSource? _cancel;
    private Task _running = Task.CompletedTask;

    public AppUpdateCenter(AppPaths paths, SettingsService settings, AppUpdateHooks hooks, ObservabilityService? observability)
        : this(paths, settings, hooks, observability, AppUpdateSource.Choose(Environment.GetEnvironmentVariable(AppUpdateSource.RehearsalVariable)))
    {
    }

    internal AppUpdateCenter(AppPaths paths, SettingsService settings, AppUpdateHooks hooks, ObservabilityService? observability, AppUpdateSource source)
    {
        _paths = paths;
        _settings = settings;
        _hooks = hooks;
        _observability = observability;
        var clients = new ToolHttpClients(injected: null, settings);
        var downloader = new ComponentHttpDownloader(
            (timeout, redirect) => (clients.Acquire(timeout, out bool owns, redirect), owns),
            observability,
            allowLoopbackForTesting: source.IsLocal);
        _finder = new AppReleaseFinder(source, clients, downloader);
        _files = new AppUpdateFiles(paths, downloader);
        _memory = AppUpdateMemory.Load(paths);
        AppSettings now = settings.GetSnapshot();
        (_channel, _skipped) = (now.AppUpdateChannel, now.SkippedAppVersion);
        settings.SettingsChanged += OnSettingsChanged;
    }

    public event Action<AppUpdateState>? Changed;

    public AppUpdateState State
    {
        get
        {
            lock (_lock)
            {
                AppRelease? release = _memory.Channel == _channel && IsNewer(_memory.Release) ? _memory.Release : null;
                return _progress with
                {
                    CheckedAtUtc = _memory.Channel == _channel ? _memory.CheckedAtUtc : null,
                    Release = _hooks.CanInstall ? release : release is null ? null : release with { Package = null },
                    Skipped = release is not null && release.Version == _skipped,
                    LastFailure = _memory.LastFailure,
                };
            }
        }
    }

    /// <summary>Reports how the last restart to update ended, removes its files, and starts the daily checks.</summary>
    public void Start()
    {
        ReportLastUpdate();
        _files.Clean(keep: State.Release?.Package?.FileName);
        _ = RunDailyChecksAsync();
    }

    /// <param name="force">False: only when the last result is older than a day or from the other channel.</param>
    /// <param name="announce">Whether the user has to be told; not needed for someone who is looking at the result.</param>
    public async Task<AppUpdateState> CheckAsync(bool force, bool announce, CancellationToken ct = default)
    {
        await _checking.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AppUpdateChannelKind channel;
            lock (_lock)
            {
                // What is being prepared must not turn into something else.
                if (_progress.Phase is not (AppUpdatePhase.Idle or AppUpdatePhase.Failed) || (!force && !IsDue))
                {
                    return State;
                }

                channel = _channel;
                _progress = new AppUpdateState(Checking: true);
            }

            Push();
            await CheckNowAsync(channel, announce, ct).ConfigureAwait(false);
        }
        finally
        {
            _checking.Release();
            Push();
        }

        return State;
    }

    /// <summary>Downloads and unpacks the new version in the background.</summary>
    public AppUpdateState Prepare()
    {
        lock (_lock)
        {
            if (State is { Phase: AppUpdatePhase.Idle or AppUpdatePhase.Failed, Checking: false, Release: { Package: { } package } release })
            {
                _cancel = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
                _progress = new AppUpdateState(AppUpdatePhase.Downloading, TotalBytes: package.Size);
                CancellationToken ct = _cancel.Token;
                _running = Task.Run(() => PrepareAsync(release.Version, package, ct), CancellationToken.None);
            }
        }

        Push();
        return State;
    }

    public async Task<AppUpdateState> CancelAsync()
    {
        Task running;
        lock (_lock)
        {
            _cancel?.Cancel();
            running = _running;
        }

        await running.ConfigureAwait(false);
        return State;
    }

    /// <summary>Starts the updater, which waits for the program to close. The caller closes it.</summary>
    public AppUpdateState Restart()
    {
        lock (_lock)
        {
            if (_progress.Phase != AppUpdatePhase.Ready || State.Release is not { } release)
            {
                return State;
            }

            if (_hooks.IsBusy())
            {
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.AppUpdateBusy, "Tasks or component updates are running.");
            }

            Remember(m => m with { InstallingVersion = release.Version, InstallingSinceUtc = DateTimeOffset.UtcNow });
            try
            {
                _hooks.StartUpdater(_files.StageDir);
                _progress = new AppUpdateState(AppUpdatePhase.Restarting);
            }
            catch (Exception ex)
            {
                _progress = Failed(ex);
            }
        }

        Push();
        return State;
    }

    public async ValueTask DisposeAsync()
    {
        _settings.SettingsChanged -= OnSettingsChanged;
        await _disposed.CancelAsync().ConfigureAwait(false);
        await _running.ConfigureAwait(false);
    }

    private bool IsDue => _memory.Channel != _channel || !(DateTimeOffset.UtcNow - _memory.CheckedAtUtc < CheckAgainAfter);

    private bool IsNewer(AppRelease? release) =>
        SemanticVersion.TryParse(release?.Version) is { } version && version.CompareTo(SemanticVersion.TryParse(_hooks.CurrentVersion)) > 0;

    private async Task RunDailyChecksAsync()
    {
        try
        {
            // Not while the program is starting, and later often enough to notice that a day has passed or the network is back.
            await Task.Delay(_hooks.FirstCheckAfter, _disposed.Token).ConfigureAwait(false);
            RemoveOldUpdater();
            while (true)
            {
                await CheckAsync(force: false, announce: true, _disposed.Token).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromHours(1), _disposed.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The program is closing.
        }
    }

    private async Task CheckNowAsync(AppUpdateChannelKind channel, bool announce, CancellationToken ct)
    {
        try
        {
            AppRelease? found = await _finder.FindNewerAsync(_hooks.CurrentVersion, channel, _paths.TempDir, ct).ConfigureAwait(false);
            bool tell;
            lock (_lock)
            {
                bool news = found is not null && channel == _channel && found.Version != _skipped && found.Version != _memory.AnnouncedVersion;
                tell = news && announce;
                Remember(m => m with
                {
                    CheckedAtUtc = DateTimeOffset.UtcNow,
                    Channel = channel,
                    Release = found,
                    AnnouncedVersion = news ? found!.Version : m.AnnouncedVersion,
                });
                _progress = new AppUpdateState();
            }

            if (tell)
            {
                _hooks.Notify(
                    "info",
                    ContractCodeCatalog.Notifications.AppUpdateAvailable,
                    new() { [ContractCodeCatalog.Notifications.ParamVersion] = found!.Version });
            }
        }
        catch (Exception ex)
        {
            bool cancelled = ct.IsCancellationRequested;
            lock (_lock)
            {
                _progress = cancelled ? new AppUpdateState() : Failed(ex, checking: true);
            }

            if (cancelled)
            {
                throw;
            }
        }
    }

    private async Task PrepareAsync(string version, AppUpdatePackage package, CancellationToken ct)
    {
        AppUpdateState outcome;
        try
        {
            await _files.PrepareAsync(
                version,
                package,
                p => Set(new AppUpdateState(
                    AppUpdatePhase.Downloading,
                    DownloadedBytes: p.DownloadedBytes,
                    TotalBytes: p.TotalBytes ?? package.Size,
                    SpeedBytesPerSec: p.SpeedBytesPerSec)),
                () => Set(new AppUpdateState(AppUpdatePhase.Verifying)),
                ct).ConfigureAwait(false);
            outcome = new AppUpdateState(AppUpdatePhase.Ready);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            outcome = new AppUpdateState();
        }
        catch (Exception ex)
        {
            outcome = Failed(ex);
        }

        Set(outcome);
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        bool channelChanged;
        lock (_lock)
        {
            if (settings.AppUpdateChannel == _channel && settings.SkippedAppVersion == _skipped)
            {
                return;
            }

            channelChanged = settings.AppUpdateChannel != _channel;
            (_channel, _skipped) = (settings.AppUpdateChannel, settings.SkippedAppVersion);
        }

        Push();
        if (channelChanged)
        {
            _ = CheckOtherChannelAsync();
        }
    }

    private async Task CheckOtherChannelAsync()
    {
        try
        {
            // A version of the other channel that is being prepared is not wanted any more.
            await CancelAsync().ConfigureAwait(false);
            lock (_lock)
            {
                if (_progress.Phase != AppUpdatePhase.Restarting)
                {
                    _progress = new AppUpdateState();
                }
            }

            await CheckAsync(force: false, announce: false, _disposed.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The program is closing.
        }
    }

    private void ReportLastUpdate()
    {
        lock (_lock)
        {
            if (_memory.InstallingVersion is not { } version)
            {
                return;
            }

            if (version == _hooks.CurrentVersion)
            {
                // Not forgotten: this start may still turn out to be a bad one, and the old version then has to know.
                Remember(m => m with { LastFailure = null });
                return;
            }

            if (RollbackReport.Read(_paths) is not { } report || report.AtUtc < _memory.InstallingSinceUtc)
            {
                return;
            }

            Remember(m => m with { InstallingVersion = null, LastFailure = new AppUpdateFailure(version, report.Reason, report.AtUtc) });
            _hooks.Notify(
                "warning",
                ContractCodeCatalog.Notifications.AppUpdateTakenBack,
                new()
                {
                    [ContractCodeCatalog.Notifications.ParamVersion] = version,
                    [ContractCodeCatalog.Notifications.ParamReason] = System.Text.Json.JsonSerializer.SerializeToElement(report.Reason).GetString()!,
                });
        }
    }

    /// <summary>The updater works from a copy of itself. By now it has long finished.</summary>
    private void RemoveOldUpdater()
    {
        try
        {
            string copy = Path.Combine(_paths.TempDir, "updater");
            if (Directory.Exists(copy))
            {
                Directory.Delete(copy, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again at the next start.
        }
    }

    private AppUpdateState Failed(Exception ex, bool checking = false)
    {
        _observability?.Log(TraceLogLevel.Warning, checking ? "app_update.check" : "app_update.install", ex.Message);
        string code = ex is ToolchainException known ? known.Code
            : checking ? ContractCodeCatalog.IpcErrors.ToolCheckFailed
            : ex is HttpRequestException or HttpIOException or TimeoutException or OperationCanceledException ? ContractCodeCatalog.IpcErrors.ToolDownloadFailed
            : ContractCodeCatalog.IpcErrors.ToolInstallFailed;
        return new AppUpdateState(
            checking ? AppUpdatePhase.Idle : AppUpdatePhase.Failed,
            ErrorCode: code,
            ErrorParameters: new Dictionary<string, string>(StringComparer.Ordinal) { ["message"] = ex.Message });
    }

    /// <summary>Only inside the lock.</summary>
    private void Remember(Func<AppUpdateMemory, AppUpdateMemory> change)
    {
        _memory = change(_memory);
        _memory.Save(_paths);
    }

    private void Set(AppUpdateState progress)
    {
        lock (_lock)
        {
            _progress = progress;
        }

        Push();
    }

    private void Push() => Changed?.Invoke(State);
}
