using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Processing;
using FluentYTDL.Core.Routes;

namespace FluentYTDL.Core.Download;

/// <summary>
/// Gets a task that failed ready to run again, either going on where it stopped or from the beginning.
/// Whether it may try again is up to <see cref="AutoRetryBudget"/>.
/// </summary>
internal sealed class TaskRetry(DiagnosticsEngine diagnostics, TaskStateWriter state, ObservabilityService observability)
{
    /// <summary>How retries wait; tests do not.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    /// <returns>Why a task failed, or null for errors in the program itself.</returns>
    public DiagnosisResult? Diagnose(Exception failure) => failure switch
    {
        ExtractionException ex => ex.Diagnosis,
        InvalidDataException => diagnostics.Diagnose(0, DownloadedFileCheck.IncompleteMessage, phase: "postprocess"),
        _ => null,
    };

    /// <summary>Waits, then keeps what was downloaded so far unless that is what is broken.</summary>
    public async Task<QueuedDownloadWork> WaitAsync(
        QueuedDownloadWork work,
        ActiveTaskExecution exec,
        RouteAttempts attempts,
        DiagnosisResult diagnosis,
        TimeSpan wait,
        string runId,
        CancellationToken ct)
    {
        observability.Log(
            TraceLogLevel.Warning,
            "download.auto_retry",
            $"[{diagnosis.Code}] Trying again in {wait.TotalSeconds:0} s.",
            taskId: work.InitialRecord.Id,
            runId: runId);
        await state.PersistAsync(exec, TaskStatusKind.Queued, "waiting_auto_retry").ConfigureAwait(false);
        await Delay(wait, ct).ConfigureAwait(false);
        attempts.TryCurrentAgain();

        if (diagnosis.Code == "file_incomplete")
        {
            return StartOver(work, exec, attempts);
        }

        StagingTransaction? staging;
        TaskRecord current;
        lock (exec.StateLock)
        {
            staging = exec.Staging;
            exec.Staging = null;
            exec.Tracker = null;
            current = exec.CurrentRecord;
        }

        if (staging is null)
        {
            return work;
        }

        staging.PreserveForResume();
        staging.Dispose();
        return work with { InitialRecord = current, IsResume = true };
    }

    /// <summary>Throws away everything the failed route read and downloaded.</summary>
    public static QueuedDownloadWork StartOver(QueuedDownloadWork work, ActiveTaskExecution exec, RouteAttempts attempts)
    {
        StagingTransaction? staging;
        lock (exec.StateLock)
        {
            staging = exec.Staging;
            exec.Staging = null;
            exec.Tracker = null;
            exec.CurrentRecord = exec.CurrentRecord with { ProgressRatio = 0, DownloadedBytes = null, TotalBytes = null, Streams = null };
        }

        staging?.Dispose();
        return work with
        {
            Intent = work.Intent with { ForceGuestMode = attempts.Current.Guest, YtDlpCore = null },
            Media = null,
            Plan = null,
            IsResume = false,
        };
    }
}
