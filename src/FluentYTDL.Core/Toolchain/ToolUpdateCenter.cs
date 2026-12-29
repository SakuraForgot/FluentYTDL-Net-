using System.Net.Http;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;

namespace FluentYTDL.Core.Toolchain;

/// <summary>
/// Knows for every component whether there is an update and how far a running one is, so any page can be opened or
/// closed meanwhile. Checks, queues, cancels; the installing itself is done by <see cref="ToolchainManager"/>.
/// </summary>
public sealed class ToolUpdateCenter : IAsyncDisposable
{
    private const int MaxParallelUpdates = 2;

    private readonly Func<ToolUpdateTarget, bool, CancellationToken, Task<ToolReleaseCheckResult>> _check;
    private readonly Func<ToolUpdateTarget, CancellationToken, Task<ToolStatusRecord>> _install;
    private readonly Func<ToolUpdateTarget, bool> _isInstalled;
    private readonly Func<ToolUpdateTarget, Task> _installed;
    private readonly ObservabilityService? _observability;
    private readonly SemaphoreSlim _slots = new(MaxParallelUpdates, MaxParallelUpdates);
    private readonly CancellationTokenSource _disposed = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<ToolUpdateTarget, Entry> _entries = Components.ToDictionary(c => c, c => new Entry(new ToolUpdateState(c)));
    private int _checksRunning;

    /// <param name="installed">Runs after a component was installed and before its update counts as done.</param>
    public ToolUpdateCenter(ToolchainManager tools, Func<ToolUpdateTarget, Task> installed, ObservabilityService? observability)
        : this(
            (target, force, ct) => tools.CheckToolUpdateAsync(target.Kind, target.YtDlpCore ?? default, force, ct),
            (target, ct) => tools.DownloadAndApplyToolUpdateAsync(target.Kind, target.YtDlpCore ?? default, ct),
            tools.IsInstalled,
            installed,
            observability)
    {
        tools.DownloadProgressChanged += OnProgress;
    }

    internal ToolUpdateCenter(
        Func<ToolUpdateTarget, bool, CancellationToken, Task<ToolReleaseCheckResult>> check,
        Func<ToolUpdateTarget, CancellationToken, Task<ToolStatusRecord>> install,
        Func<ToolUpdateTarget, bool> isInstalled,
        Func<ToolUpdateTarget, Task> installed,
        ObservabilityService? observability)
    {
        _check = check;
        _install = install;
        _isInstalled = isInstalled;
        _installed = installed;
        _observability = observability;
    }

    /// <summary>In the order they are listed. ffprobe comes with FFmpeg.</summary>
    public static IReadOnlyList<ToolUpdateTarget> Components { get; } =
    [
        .. YtDlpCores.All.Select(core => new ToolUpdateTarget(ExternalToolKind.YtDlp, core)),
        new(ExternalToolKind.Ffmpeg),
        new(ExternalToolKind.Deno),
        new(ExternalToolKind.PotProvider),
        new(ExternalToolKind.AtomicParsley),
    ];

    public event Action<ToolUpdatesSnapshot>? Changed;

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _entries.Values.Any(e => e.Running is not null);
            }
        }
    }

    public ToolUpdatesSnapshot Snapshot()
    {
        lock (_lock)
        {
            ToolUpdateState[] items = [.. Components.Select(c => _entries[c].State)];
            return new ToolUpdatesSnapshot(
                _checksRunning > 0,
                items.Min(i => i.Release?.CheckedAtUtc),
                items.Count(IsWaitingToBeUpdated),
                items);
        }
    }

    /// <summary>Looks for updates of everything installed. One that cannot be checked does not hold up the others.</summary>
    public async Task<ToolUpdatesSnapshot> CheckAsync(bool force, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _checksRunning++;
        }

        Push();
        try
        {
            await Task.WhenAll(Components.Select(target => CheckOneAsync(target, force, ct))).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                _checksRunning--;
            }

            Push();
        }

        return Snapshot();
    }

    /// <summary>
    /// For when files changed without an update from here: a file was imported, or something that waited for the running
    /// tasks was put in place, or a task fetched a missing core.
    /// </summary>
    public async Task RecheckAsync(CancellationToken ct = default)
    {
        // Whatever showed progress without being started from here has ended, also when there is no network to check with.
        Settle(s => s.Phase is not (ToolUpdatePhase.Failed or ToolUpdatePhase.WaitingForTasks));
        await CheckAsync(force: false, ct).ConfigureAwait(false);
        Settle(s => s.Phase == ToolUpdatePhase.WaitingForTasks && s.Release?.StatusCode != "tool_pending_apply");
    }

    /// <summary>Starts the updates and returns; those already on their way are left alone.</summary>
    public void Start(IReadOnlyList<ToolUpdateTarget> targets)
    {
        lock (_lock)
        {
            foreach (ToolUpdateTarget target in targets.Count > 0 ? targets : [.. Components.Where(c => IsWaitingToBeUpdated(_entries[c].State))])
            {
                if (!_entries.TryGetValue(target, out Entry? entry) || entry.State.Phase is not (ToolUpdatePhase.Idle or ToolUpdatePhase.Failed))
                {
                    continue;
                }

                var cancel = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
                entry.Cancel = cancel;
                entry.State = Resting(entry.State) with { Phase = ToolUpdatePhase.Queued, StepCount = StepCount(target), CanCancel = true };
                entry.Running = Task.Run(() => RunAsync(target, entry, cancel));
            }
        }

        Push();
    }

    /// <summary>Stops an update. Not possible any more while files are being replaced.</summary>
    public void Cancel(ToolUpdateTarget target)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(target, out Entry? entry) && entry.State.CanCancel)
            {
                entry.Cancel?.Cancel();
            }
        }
    }

    /// <summary>Ends when the updates that run now have ended, well or not. Empty: all of them.</summary>
    public Task WhenDoneAsync(IReadOnlyList<ToolUpdateTarget> targets)
    {
        lock (_lock)
        {
            return Task.WhenAll(_entries
                .Where(e => e.Value.Running is not null && (targets.Count == 0 || targets.Contains(e.Key)))
                .Select(e => e.Value.Running!));
        }
    }

    public void OnProgress(ToolDownloadProgressPayload progress)
    {
        var target = new ToolUpdateTarget(progress.Kind, progress.YtDlpCore);
        lock (_lock)
        {
            if (!_entries.TryGetValue(target, out Entry? entry))
            {
                return;
            }

            if (progress.Phase == "failed")
            {
                // Something that waited for the running tasks could not be put in place.
                entry.State = Failed(entry.State, ContractCodeCatalog.IpcErrors.ToolInstallFailed, string.Empty);
            }
            else
            {
                (ToolUpdatePhase phase, int step) = progress.Phase switch
                {
                    "downloading" => (ToolUpdatePhase.Downloading, 1),
                    "verifying" or "extracting" => (ToolUpdatePhase.Verifying, 2),
                    "preparing" => (ToolUpdatePhase.Preparing, 3),
                    _ => (ToolUpdatePhase.Installing, StepCount(target)),
                };
                if (step < entry.State.Step)
                {
                    return;
                }

                entry.State = entry.State with
                {
                    Phase = phase,
                    Step = step,
                    StepCount = StepCount(target),
                    DownloadedBytes = progress.DownloadedBytes,
                    TotalBytes = progress.TotalBytes,
                    SpeedBytesPerSec = progress.SpeedBytesPerSec,
                    CanCancel = entry.Running is not null && phase != ToolUpdatePhase.Installing,
                    ErrorCode = null,
                    ErrorParameters = null,
                };
            }
        }

        Push();
    }

    public async ValueTask DisposeAsync()
    {
        await _disposed.CancelAsync().ConfigureAwait(false);
        await WhenDoneAsync([]).ConfigureAwait(false);
        _disposed.Dispose();
        _slots.Dispose();
    }

    private async Task RunAsync(ToolUpdateTarget target, Entry entry, CancellationTokenSource cancel)
    {
        Func<ToolUpdateState, ToolUpdateState> outcome = Resting;
        try
        {
            await _slots.WaitAsync(cancel.Token).ConfigureAwait(false);
            try
            {
                Set(entry, s => s with { Phase = ToolUpdatePhase.Downloading, Step = 1 });
                ToolStatusRecord status = await _install(target, cancel.Token).ConfigureAwait(false);
                if (status.PendingVersion is not null)
                {
                    outcome = s => Resting(s) with { Phase = ToolUpdatePhase.WaitingForTasks };
                }
            }
            finally
            {
                _slots.Release();
            }

            await _installed(target).ConfigureAwait(false);
            await CheckOneAsync(target, force: false, _disposed.Token).ConfigureAwait(false);
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            // Asked for, so there is nothing to report, also when the interrupted step calls it something else.
        }
        catch (Exception ex)
        {
            _observability?.Log(TraceLogLevel.Warning, "toolchain.update", $"Updating {target.Kind} {target.YtDlpCore} failed: {ex.Message}");
            string code = ex is ToolchainException known ? known.Code
                : IsNetworkFailure(ex) ? ContractCodeCatalog.IpcErrors.ToolDownloadFailed
                : ContractCodeCatalog.IpcErrors.ToolInstallFailed;
            outcome = s => Failed(s, code, ex.Message);
        }

        lock (_lock)
        {
            entry.State = outcome(entry.State);
            entry.Running = null;
            entry.Cancel = null;
        }

        cancel.Dispose();
        Push();
    }

    private async Task CheckOneAsync(ToolUpdateTarget target, bool force, CancellationToken ct)
    {
        Entry entry = _entries[target];
        if (!_isInstalled(target))
        {
            Set(entry, s => s with { Release = null });
            return;
        }

        try
        {
            ToolReleaseCheckResult found = await _check(target, force, ct).ConfigureAwait(false);
            Set(entry, s => s.Phase == ToolUpdatePhase.Failed && s.Release?.CurrentVersion == found.CurrentVersion
                ? s with { Release = found }
                : s with { Release = found, ErrorCode = null, ErrorParameters = null, Phase = s.Phase == ToolUpdatePhase.Failed ? ToolUpdatePhase.Idle : s.Phase });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _observability?.Log(TraceLogLevel.Warning, "toolchain.check", $"Checking {target.Kind} {target.YtDlpCore} failed: {ex.Message}");
            Set(entry, s => s.Phase == ToolUpdatePhase.Failed
                ? s
                : s with { ErrorCode = ContractCodeCatalog.IpcErrors.ToolCheckFailed, ErrorParameters = Message(ex.Message) });
        }
    }

    private void Settle(Func<ToolUpdateState, bool> which)
    {
        lock (_lock)
        {
            foreach (Entry entry in _entries.Values.Where(e => e.Running is null && e.State.Phase != ToolUpdatePhase.Idle && which(e.State)))
            {
                entry.State = Resting(entry.State);
            }
        }

        Push();
    }

    private void Set(Entry entry, Func<ToolUpdateState, ToolUpdateState> change)
    {
        lock (_lock)
        {
            entry.State = change(entry.State);
        }

        Push();
    }

    private void Push() => Changed?.Invoke(Snapshot());

    private static bool IsWaitingToBeUpdated(ToolUpdateState state) =>
        state.Release?.Verdict == ToolUpdateVerdict.Update && state.Phase is ToolUpdatePhase.Idle or ToolUpdatePhase.Failed;

    private static int StepCount(ToolUpdateTarget target) => target.Kind == ExternalToolKind.PotProvider ? 4 : 3;

    private static ToolUpdateState Resting(ToolUpdateState state) => new(state.Target, Release: state.Release);

    private static ToolUpdateState Failed(ToolUpdateState state, string code, string message) =>
        Resting(state) with { Phase = ToolUpdatePhase.Failed, ErrorCode = code, ErrorParameters = Message(message) };

    private static Dictionary<string, string> Message(string message) => new(StringComparer.Ordinal) { ["message"] = message };

    /// <summary>The HTTP client also reports its own timeout as a cancellation.</summary>
    private static bool IsNetworkFailure(Exception ex) =>
        ex is HttpRequestException or HttpIOException or TimeoutException or OperationCanceledException;

    private sealed class Entry(ToolUpdateState state)
    {
        public ToolUpdateState State { get; set; } = state;
        public Task? Running { get; set; }
        public CancellationTokenSource? Cancel { get; set; }
    }
}
