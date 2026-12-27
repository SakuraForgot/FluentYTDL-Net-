using System.Diagnostics;
using FluentYTDL.Contracts.Tasks;

namespace FluentYTDL.Core.Download;

/// <summary>
/// Turns the output lines of one yt-dlp run into the task's live progress, at most one update every 150 ms
/// unless something visible changed.
/// </summary>
internal sealed class DownloadProgressReporter(
    ActiveTaskExecution exec,
    StreamDownloadTracker tracker,
    TaskStateWriter state,
    double? expectedClipSec,
    CancellationToken ct)
{
    private long _lastEmitTicks;

    /// <summary>The finished file, when yt-dlp printed its path.</summary>
    public string? ReportedPrimaryPath { get; private set; }

    public void HandleLine(string line)
    {
        if (ct.IsCancellationRequested)
        {
            return;
        }

        DownloadProgressUpdate? prog = DownloadCommandBuilder.TryParseProgressLine(line, expectedClipSec);
        if (prog is not null)
        {
            TaskRecord? emitSnapshot = null;
            bool forceEmit = false;

            if (string.Equals(prog.Stage, "postprocess", StringComparison.Ordinal))
            {
                bool isFinished = string.Equals(prog.PostProcessStatus, "finished", StringComparison.OrdinalIgnoreCase);
                PostProcessProgressSnapshot ppSnap = tracker.ObservePostProcess(prog.PostProcessKind, isFinished);

                lock (exec.StateLock)
                {
                    if (exec.IsSuspended || exec.UserRequestedPause || exec.IsCancelledByUser || exec.SuppressPersistence || ct.IsCancellationRequested)
                    {
                        return;
                    }

                    if (ppSnap.IsPreDownloadAuxiliary)
                    {
                        forceEmit = exec.CurrentRecord.Status != TaskStatusKind.Downloading
                            || exec.CurrentRecord.ActiveStreamKind != ppSnap.StreamKind;
                        exec.CurrentRecord = exec.CurrentRecord with
                        {
                            Status = TaskStatusKind.Downloading,
                            ActiveStreamKind = ppSnap.StreamKind,
                            ActiveStreamIndex = null,
                            ActiveStreamTotal = null,
                            ActivePostProcessKind = null,
                            ProgressRatio = ppSnap.GlobalRatio,
                            SpeedBytesPerSec = null,
                            EtaSeconds = null,
                            UpdatedAtMs = TaskStateWriter.NowMs(),
                        };
                    }
                    else
                    {
                        TaskPostProcessKind? ppKind = tracker.ToDisplayedPostProcessKind(prog.PostProcessKind, exec.CurrentRecord.ActivePostProcessKind)
                            ?? exec.CurrentRecord.ActivePostProcessKind
                            ?? ppSnap.PostProcessKind;
                        forceEmit = exec.CurrentRecord.Status != TaskStatusKind.PostProcessing
                            || exec.CurrentRecord.ActivePostProcessKind != ppKind;
                        exec.CurrentRecord = exec.CurrentRecord with
                        {
                            Status = TaskStatusKind.PostProcessing,
                            ActiveStreamKind = null,
                            ActiveStreamIndex = null,
                            ActiveStreamTotal = null,
                            ActivePostProcessKind = ppKind,
                            ProgressRatio = ppSnap.GlobalRatio,
                            SpeedBytesPerSec = null,
                            EtaSeconds = null,
                            UpdatedAtMs = TaskStateWriter.NowMs(),
                        };
                    }

                    long nowTicks = Stopwatch.GetTimestamp();
                    if (forceEmit || (nowTicks - _lastEmitTicks) * 1000.0 / Stopwatch.Frequency >= 150.0)
                    {
                        _lastEmitTicks = nowTicks;
                        emitSnapshot = exec.CurrentRecord;
                    }
                }
            }
            else if (string.Equals(prog.Stage, "clipping", StringComparison.Ordinal))
            {
                double nextRatio = tracker.UpdateClipping(prog.Ratio);
                lock (exec.StateLock)
                {
                    if (exec.IsSuspended || exec.UserRequestedPause || exec.IsCancelledByUser || exec.SuppressPersistence || ct.IsCancellationRequested)
                    {
                        return;
                    }

                    exec.CurrentRecord = exec.CurrentRecord with
                    {
                        Status = TaskStatusKind.Downloading,
                        ActivePostProcessKind = null,
                        SpeedBytesPerSec = null,
                        EtaSeconds = null,
                        ProgressRatio = nextRatio,
                        UpdatedAtMs = TaskStateWriter.NowMs(),
                    };
                    long nowTicks = Stopwatch.GetTimestamp();
                    if ((nowTicks - _lastEmitTicks) * 1000.0 / Stopwatch.Frequency >= 150.0)
                    {
                        _lastEmitTicks = nowTicks;
                        emitSnapshot = exec.CurrentRecord;
                    }
                }
            }
            else
            {
                StreamProgressSnapshot snap = tracker.ObserveDownload(prog);
                bool isStreamFinished = string.Equals(prog.Stage, "postprocessing", StringComparison.Ordinal);
                bool isAuxiliaryPreStream = snap.StreamKind is TaskStreamKind.Subtitle or TaskStreamKind.Cover && tracker.HasPrimaryMedia;

                lock (exec.StateLock)
                {
                    if (exec.IsSuspended || exec.UserRequestedPause || exec.IsCancelledByUser || exec.SuppressPersistence || ct.IsCancellationRequested)
                    {
                        return;
                    }

                    if (isAuxiliaryPreStream)
                    {
                        TaskStreamKind? displayKind = isStreamFinished ? tracker.InitialStreamKind : snap.StreamKind;
                        forceEmit = isStreamFinished
                            || exec.CurrentRecord.Status != TaskStatusKind.Downloading
                            || exec.CurrentRecord.ActiveStreamKind != displayKind;
                        exec.CurrentRecord = exec.CurrentRecord with
                        {
                            Status = TaskStatusKind.Downloading,
                            ActiveStreamKind = displayKind,
                            ActiveStreamIndex = null,
                            ActiveStreamTotal = null,
                            ActivePostProcessKind = null,
                            ProgressRatio = snap.GlobalRatio,
                            SpeedBytesPerSec = null,
                            EtaSeconds = null,
                            UpdatedAtMs = TaskStateWriter.NowMs(),
                        };
                    }
                    else
                    {
                        bool allPrimaryFinished = isStreamFinished && tracker.IsPrimaryMediaCompleted;
                        double? effectiveSpeed = allPrimaryFinished ? null : snap.SpeedBytesPerSec;
                        int? effectiveEta = allPrimaryFinished ? null : snap.EtaSeconds;
                        bool gainedLiveTelemetry =
                            (exec.CurrentRecord.SpeedBytesPerSec is not > 0 && effectiveSpeed is > 0)
                            || (exec.CurrentRecord.EtaSeconds is null && effectiveEta is not null);
                        forceEmit = isStreamFinished
                            || gainedLiveTelemetry
                            || exec.CurrentRecord.Status != TaskStatusKind.Downloading
                            || exec.CurrentRecord.ActiveStreamKind != snap.StreamKind
                            || exec.CurrentRecord.ActiveStreamIndex != snap.StreamIndex
                            || exec.CurrentRecord.ActiveStreamTotal != snap.StreamTotal;
                        exec.CurrentRecord = exec.CurrentRecord with
                        {
                            Status = TaskStatusKind.Downloading,
                            ActiveStreamKind = snap.StreamKind,
                            ActiveStreamIndex = snap.StreamIndex,
                            ActiveStreamTotal = snap.StreamTotal,
                            ActivePostProcessKind = null,
                            ProgressRatio = snap.GlobalRatio,
                            SpeedBytesPerSec = effectiveSpeed,
                            EtaSeconds = effectiveEta,
                            DownloadedBytes = snap.DownloadedBytes,
                            TotalBytes = snap.TotalBytes,
                            TotalBytesIsEstimate = snap.TotalBytesIsEstimate,
                            Streams = snap.Streams,
                            UpdatedAtMs = TaskStateWriter.NowMs(),
                        };
                    }

                    long nowTicks = Stopwatch.GetTimestamp();
                    if (forceEmit || (nowTicks - _lastEmitTicks) * 1000.0 / Stopwatch.Frequency >= 150.0)
                    {
                        _lastEmitTicks = nowTicks;
                        emitSnapshot = exec.CurrentRecord;
                    }
                }
            }

            if (emitSnapshot is not null)
            {
                state.Notify(emitSnapshot);
            }

            return;
        }

        string trimmed = line.Trim();
        if (!trimmed.StartsWith('[') && !trimmed.StartsWith("WARNING:", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase) && File.Exists(trimmed))
        {
            ReportedPrimaryPath = trimmed;
        }
    }
}
