using System.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Download;

/// <summary>A task waiting in the queue, with whatever was already read for it.</summary>
/// <param name="ReadAgain">What was read about the video before is out of date, even if it is still remembered.</param>
internal sealed record QueuedDownloadWork(
    ParsedUrlTarget Target,
    EffectiveIntent Intent,
    TaskRecord InitialRecord,
    CanonicalMedia? Media,
    ExecutionPlan? Plan,
    bool IsResume,
    bool ReadAgain = false);

/// <summary>The live state of a running task. Read and change it under <see cref="StateLock"/>.</summary>
internal sealed class ActiveTaskExecution(
    TaskRecord initial,
    CancellationTokenSource cts,
    bool holdsConcurrencySlot,
    bool isResume)
{
    private readonly TaskCompletionSource _finishedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Lock StateLock { get; } = new();
    public TaskRecord CurrentRecord { get; set; } = initial;
    public CancellationTokenSource Cts { get; } = cts;
    public Process? Process { get; set; }
    public ManagedProcessController? ProcessController { get; set; }
    public StagingTransaction? Staging { get; set; }
    public StreamDownloadTracker? Tracker { get; set; }
    public string? OutputDirectory { get; set; }
    public bool UserRequestedPause { get; set; }
    public bool IsCancelledByUser { get; set; }
    public bool SuppressPersistence { get; set; }
    public bool IsSuspended { get; set; }
    public TaskStatusKind? SuspendedFromStatus { get; set; }
    public bool HoldsConcurrencySlot { get; set; } = holdsConcurrencySlot;
    public bool IsResume { get; } = isResume;
    public Task FinishedTask => _finishedTcs.Task;

    public void MarkFinished() => _finishedTcs.TrySetResult();

    /// <summary>
    /// Ends the frozen program of a paused task. The task stays paused and keeps what it downloaded, so resuming
    /// starts a new program that carries on from there. Does nothing for a task that is not frozen.
    /// </summary>
    public bool StopSuspended()
    {
        ManagedProcessController? controller;
        lock (StateLock)
        {
            if (!IsSuspended)
            {
                return false;
            }

            IsSuspended = false;
            UserRequestedPause = true;
            Staging?.PreserveForResume();
            controller = ProcessController;
        }

        Cancel();
        controller?.KillTree();
        return true;
    }

    public void Cancel()
    {
        try
        {
            Cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The task ended by itself at this very moment.
        }
    }
}
