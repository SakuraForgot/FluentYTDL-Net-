using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Processing;
using FluentYTDL.Core.Routes;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Download;

/// <summary>
/// Manages queued download execution, blind-preset pre-download resolution & quality-floor checking,
/// global single-slot <c>precise</c> clipping mutex, process pause/resume/cancel,
/// same-volume <see cref="StagingTransaction"/> + <see cref="PostProcessor"/> delivery, and WAL persistence.
/// </summary>
public sealed class DownloadEngine : IAsyncDisposable
{
    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly DiagnosticsEngine _diagnostics;
    private readonly SqliteDatabase _db;
    private readonly AuthService _auth;
    private readonly ExtractionCoordinator _extractor;
    private readonly PostProcessor _postProcessor;
    private readonly ObservabilityService _observability;
    private readonly NetworkGatekeeper _gatekeeper;
    private readonly ComponentActivityCoordinator? _activity;
    private readonly TaskStateWriter _state;
    private readonly TaskPlanPreparer _planPreparer;
    private readonly YtDlpDownloadRun _ytDlpRun;
    private readonly QualityShelf _shelf;

    private readonly DynamicConcurrencyLimiter _concurrencyLimiter;
    private readonly SemaphoreSlim _preciseClipMutex = new(1, 1);
    private readonly Lock _lifecycleLock = new();
    private readonly Dictionary<string, QueuedDownloadWork> _pendingQueue = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ActiveTaskExecution> _activeTasks = new(StringComparer.Ordinal);
    private readonly Channel<QueuedDownloadWork> _queue = Channel.CreateUnbounded<QueuedDownloadWork>();
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _dispatcherTask;

    public DownloadEngine(
        AppPaths paths,
        SettingsService settings,
        SqliteDatabase db,
        AuthService auth,
        ToolchainManager toolchain,
        PotSupervisor pot,
        ExtractionCoordinator extractor,
        PostProcessor postProcessor,
        DiagnosticsEngine diagnostics,
        ObservabilityService observability,
        NetworkGatekeeper gatekeeper,
        ComponentActivityCoordinator? activity = null)
    {
        _paths = paths;
        _settings = settings;
        _diagnostics = diagnostics;
        _db = db;
        _auth = auth;
        _extractor = extractor;
        _postProcessor = postProcessor;
        _observability = observability;
        _gatekeeper = gatekeeper;
        _activity = activity;
        _state = new TaskStateWriter(db, record => TaskUpdated?.Invoke(record));
        Routes = new RouteRunner(settings, auth, extractor, observability);
        _shelf = new QualityShelf(db, gatekeeper, observability, (id, ct) => RetryTaskAsync(id, ct));
        toolchain.YtDlpCoreInstalled += Routes.ForgetWhatWorked;
        toolchain.YtDlpCoreInstalled += () => _ = _shelf.RetryAllAsync("a yt-dlp core was installed", _shutdownCts.Token);
        auth.AccountReady += platform =>
        {
            if (platform == AccountPlatformKind.YouTube)
            {
                _ = _shelf.RetryAllAsync("the account changed", _shutdownCts.Token);
            }
        };
        _planPreparer = new TaskPlanPreparer(auth, Routes, pot, observability, _state, _shelf, HasPendingWork);
        _ytDlpRun = new YtDlpDownloadRun(paths, auth, toolchain, pot, diagnostics, observability, gatekeeper, _state);

        int maxConcurrent = Math.Clamp(_settings.GetSnapshot().MaxConcurrentDownloads, 1, 6);
        _concurrencyLimiter = new DynamicConcurrencyLimiter(maxConcurrent);
        _dispatcherTask = Task.Run(() => DispatchLoopAsync(_shutdownCts.Token));
    }

    /// <summary>Renews dead account sessions. Without it, a dead session is only reported.</summary>
    public AccountSessionManager? Sessions { get; init; }

    /// <summary>Shared with everything else that reads videos, so all of it knows which route worked last.</summary>
    public RouteRunner Routes { get; }

    public event Action<TaskRecord>? TaskUpdated;

    /// <summary>The queue is done, and this many of its tasks wait because YouTube held back a better picture.</summary>
    public event Action<int>? TasksShelved;

    internal YtDlpRunner? DownloadRunnerOverride { get; set; }

    /// <summary>How automatic retries wait; tests do not.</summary>
    internal Func<TimeSpan, CancellationToken, Task> RetryDelay { get; set; } = Task.Delay;

    public int ActiveCount => _activeTasks.Count;

    public int MaxConcurrency => _concurrencyLimiter.CurrentMax;

    public void SetMaxConcurrency(int maxConcurrent) =>
        _concurrencyLimiter.SetMaxConcurrency(maxConcurrent);

    public TaskPageResult OverlayActiveTaskSnapshots(TaskPageResult page)
    {
        if (_activeTasks.IsEmpty || page.Items.Count == 0)
        {
            return page;
        }

        List<TaskRecord>? updated = null;
        for (int i = 0; i < page.Items.Count; i++)
        {
            TaskRecord item = page.Items[i];
            if (_activeTasks.TryGetValue(item.Id, out ActiveTaskExecution? exec))
            {
                TaskRecord? live = null;
                lock (exec.StateLock)
                {
                    if (!exec.SuppressPersistence)
                    {
                        live = exec.CurrentRecord;
                    }
                }

                if (live is not null)
                {
                    updated ??= [.. page.Items];
                    updated[i] = live;
                }
            }
        }

        return updated is null ? page : page with { Items = updated };
    }

    public async Task<TaskRecord> EnqueueAsync(
        ParsedUrlTarget target,
        EffectiveIntent intent,
        CanonicalMedia? preResolvedMedia = null,
        ExecutionPlan? preResolvedPlan = null,
        CancellationToken ct = default)
    {
        string taskId = $"t_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..24];
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        string title = preResolvedMedia?.Summary.Title ?? target.VideoId ?? target.NormalizedUrl;
        string? channel = preResolvedMedia?.Summary.ChannelName;
        double? duration = preResolvedMedia?.Summary.DurationSeconds;
        string? thumbnailUrl = TaskThumbnail.Resolve(preResolvedMedia, target);

        var initial = new TaskRecord(
            Id: taskId,
            Url: target.OriginalInput,
            NormalizedUrl: target.NormalizedUrl,
            Platform: target.Platform.ToString().ToLowerInvariant(),
            VideoId: target.VideoId,
            Title: title,
            ChannelName: channel,
            DurationSeconds: duration,
            Status: TaskStatusKind.Queued,
            StatusDetailCode: null,
            ProgressRatio: 0,
            SpeedBytesPerSec: null,
            EtaSeconds: null,
            DownloadedBytes: null,
            TotalBytes: null,
            EffectiveIntentJson: JsonSerializer.Serialize(intent, AppJsonContext.Default.EffectiveIntent),
            ExecutionPlanJson: preResolvedPlan is not null
                ? JsonSerializer.Serialize(preResolvedPlan, AppJsonContext.Default.ExecutionPlan)
                : null,
            DiagnosisJson: null,
            FailureLogPath: null,
            CreatedAtMs: nowMs,
            UpdatedAtMs: nowMs,
            CompletedAtMs: null,
            Artifacts: [],
            ThumbnailUrl: thumbnailUrl);

        await _db.UpsertTaskAsync(initial, ct).ConfigureAwait(false);
        _state.Notify(initial);

        var work = new QueuedDownloadWork(target, intent, initial, preResolvedMedia, preResolvedPlan, IsResume: false);
        EnqueuePendingWork(work);
        return initial;
    }

    public sealed record BatchEnqueueSpec(
        ParsedUrlTarget Target,
        EffectiveIntent Intent,
        CanonicalMedia? PreResolvedMedia = null,
        ExecutionPlan? PreResolvedPlan = null,
        MediaSummary? Summary = null);

    public async Task<IReadOnlyList<TaskRecord>> EnqueueBatchAsync(
        IReadOnlyList<BatchEnqueueSpec> items,
        CancellationToken ct = default)
    {
        if (items.Count == 0)
        {
            return [];
        }

        long baseNowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var records = new List<TaskRecord>(items.Count);
        var works = new List<QueuedDownloadWork>(items.Count);

        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            BatchEnqueueSpec spec = items[i];
            MediaSummary? summary = spec.PreResolvedMedia?.Summary ?? spec.Summary;

            string taskId = $"t_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..24];
            long createdAtMs = baseNowMs + i;
            // Assign descending updated_at_ms so index 0 (first playlist item) stays at top of DESC queries.
            long updatedAtMs = baseNowMs + (items.Count - 1 - i);

            string title = !string.IsNullOrWhiteSpace(summary?.Title)
                ? summary.Title
                : (spec.Target.VideoId ?? spec.Target.NormalizedUrl);
            string? channel = summary?.ChannelName;
            double? duration = summary?.DurationSeconds;
            string? thumbnailUrl = TaskThumbnail.Resolve(spec.PreResolvedMedia, spec.Target) ?? summary?.PreviewThumbnailUrl;

            var record = new TaskRecord(
                Id: taskId,
                Url: spec.Target.OriginalInput,
                NormalizedUrl: spec.Target.NormalizedUrl,
                Platform: spec.Target.Platform.ToString().ToLowerInvariant(),
                VideoId: spec.Target.VideoId,
                Title: title,
                ChannelName: channel,
                DurationSeconds: duration,
                Status: TaskStatusKind.Queued,
                StatusDetailCode: null,
                ProgressRatio: 0,
                SpeedBytesPerSec: null,
                EtaSeconds: null,
                DownloadedBytes: null,
                TotalBytes: null,
                EffectiveIntentJson: JsonSerializer.Serialize(spec.Intent, AppJsonContext.Default.EffectiveIntent),
                ExecutionPlanJson: spec.PreResolvedPlan is not null
                    ? JsonSerializer.Serialize(spec.PreResolvedPlan, AppJsonContext.Default.ExecutionPlan)
                    : null,
                DiagnosisJson: null,
                FailureLogPath: null,
                CreatedAtMs: createdAtMs,
                UpdatedAtMs: updatedAtMs,
                CompletedAtMs: null,
                Artifacts: [],
                ThumbnailUrl: thumbnailUrl);

            records.Add(record);
            works.Add(new QueuedDownloadWork(spec.Target, spec.Intent, record, spec.PreResolvedMedia, spec.PreResolvedPlan, IsResume: false));
        }

        await _db.UpsertTasksBatchAsync(records, ct).ConfigureAwait(false);

        lock (_lifecycleLock)
        {
            foreach (QueuedDownloadWork work in works)
            {
                _pendingQueue[work.InitialRecord.Id] = work;
                _queue.Writer.TryWrite(work);
            }
        }

        return records;
    }

    public bool CancelTask(string taskId)
    {
        (bool ok, _) = CancelTaskAsync(taskId).ConfigureAwait(false).GetAwaiter().GetResult();
        return ok;
    }

    public bool PauseTask(string taskId)
    {
        (bool ok, _) = PauseTaskAsync(taskId).ConfigureAwait(false).GetAwaiter().GetResult();
        return ok;
    }

    public bool ResumePausedInFlightTask(string taskId)
    {
        lock (_lifecycleLock)
        {
            if (!_activeTasks.TryGetValue(taskId, out ActiveTaskExecution? exec))
            {
                return false;
            }

            if (TryResumeSuspendedExecutionLocked(exec, out TaskRecord? resumed, out bool shouldAcquireSlot))
            {
                if (shouldAcquireSlot)
                {
                    _concurrencyLimiter.AcquireUnchecked();
                }

                _ = _state.PersistAsync(resumed!);
                return true;
            }

            return false;
        }
    }

    public async Task<(bool Accepted, TaskRecord? UpdatedTask)> PauseTaskAsync(
        string taskId,
        CancellationToken ct = default)
    {
        QueuedDownloadWork? removedPending = null;
        ActiveTaskExecution? activeExec = null;
        TaskRecord? immediatePausedRecord = null;
        bool suspendedInPlace = false;
        bool releaseSlot = false;
        Task? waitExitTask = null;

        lock (_lifecycleLock)
        {
            if (_pendingQueue.Remove(taskId, out removedPending))
            {
                immediatePausedRecord = removedPending.InitialRecord with
                {
                    Status = TaskStatusKind.Paused,
                    StatusDetailCode = "paused_by_user",
                    SpeedBytesPerSec = null,
                    EtaSeconds = null,
                    ActiveStreamKind = null,
                    ActiveStreamIndex = null,
                    ActiveStreamTotal = null,
                    ActivePostProcessKind = null,
                    UpdatedAtMs = TaskStateWriter.NowMs(),
                };
            }
            else if (_activeTasks.TryGetValue(taskId, out activeExec))
            {
                lock (activeExec.StateLock)
                {
                    if (activeExec.IsSuspended)
                    {
                        immediatePausedRecord = activeExec.CurrentRecord;
                        suspendedInPlace = true;
                    }
                    else if (OperatingSystem.IsWindows()
                        && activeExec.ProcessController is { } controller
                        && controller.TrySuspend())
                    {
                        activeExec.SuspendedFromStatus = activeExec.CurrentRecord.Status == TaskStatusKind.PostProcessing
                            ? TaskStatusKind.PostProcessing
                            : TaskStatusKind.Downloading;
                        activeExec.IsSuspended = true;
                        activeExec.Tracker?.ResetTelemetryTimers();
                        if (activeExec.HoldsConcurrencySlot)
                        {
                            activeExec.HoldsConcurrencySlot = false;
                            releaseSlot = true;
                        }

                        immediatePausedRecord = activeExec.CurrentRecord with
                        {
                            Status = TaskStatusKind.Paused,
                            StatusDetailCode = "paused_by_user",
                            SpeedBytesPerSec = null,
                            EtaSeconds = null,
                            UpdatedAtMs = TaskStateWriter.NowMs(),
                        };
                        activeExec.CurrentRecord = immediatePausedRecord;
                        suspendedInPlace = true;
                    }
                    else
                    {
                        activeExec.UserRequestedPause = true;
                        activeExec.Tracker?.ResetTelemetryTimers();
                        activeExec.Staging?.PreserveForResume();
                        immediatePausedRecord = activeExec.CurrentRecord with
                        {
                            Status = TaskStatusKind.Paused,
                            StatusDetailCode = "paused_by_user",
                            SpeedBytesPerSec = null,
                            EtaSeconds = null,
                            ActiveStreamKind = null,
                            ActiveStreamIndex = null,
                            ActiveStreamTotal = null,
                            ActivePostProcessKind = null,
                            UpdatedAtMs = TaskStateWriter.NowMs(),
                        };
                        activeExec.CurrentRecord = immediatePausedRecord;
                        waitExitTask = activeExec.FinishedTask;
                    }
                }
            }
        }

        if (releaseSlot)
        {
            _concurrencyLimiter.Release();
        }

        if (removedPending is not null && immediatePausedRecord is not null)
        {
            await _state.PersistAsync(immediatePausedRecord, ct).ConfigureAwait(false);
            return (true, immediatePausedRecord);
        }

        if (activeExec is not null)
        {
            if (suspendedInPlace && immediatePausedRecord is not null)
            {
                await _state.PersistAsync(immediatePausedRecord, ct).ConfigureAwait(false);
                return (true, immediatePausedRecord);
            }

            activeExec.Cancel();
            if (waitExitTask is not null)
            {
                await WaitShortForExitAsync(waitExitTask, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }

            TaskRecord? latest = await _db.GetTaskAsync(taskId, ct).ConfigureAwait(false);
            return (true, latest ?? immediatePausedRecord);
        }

        TaskRecord? dbTask = await _db.GetTaskAsync(taskId, ct).ConfigureAwait(false);
        if (dbTask is { Status: TaskStatusKind.Queued or TaskStatusKind.Extracting or TaskStatusKind.Downloading or TaskStatusKind.PostProcessing })
        {
            TaskRecord paused = dbTask with
            {
                Status = TaskStatusKind.Paused,
                StatusDetailCode = "paused_by_user",
                SpeedBytesPerSec = null,
                EtaSeconds = null,
                ActiveStreamKind = null,
                ActiveStreamIndex = null,
                ActiveStreamTotal = null,
                ActivePostProcessKind = null,
                UpdatedAtMs = TaskStateWriter.NowMs(),
            };
            await _state.PersistAsync(paused, ct).ConfigureAwait(false);
            return (true, paused);
        }

        return (false, dbTask);
    }

    public async Task<(bool Accepted, TaskRecord? UpdatedTask, string? ErrorMessage)> ResumeTaskAsync(
        string taskId,
        CancellationToken ct = default)
    {
        ActiveTaskExecution? activeExec = null;
        TaskRecord? resumedInPlace = null;
        bool acquireSlot = false;
        QueuedDownloadWork? alreadyPending = null;
        Task? windingDownTask = null;

        lock (_lifecycleLock)
        {
            if (_activeTasks.TryGetValue(taskId, out activeExec))
            {
                lock (activeExec.StateLock)
                {
                    if (TryResumeSuspendedExecutionLocked(activeExec, out resumedInPlace, out acquireSlot))
                    {
                        // Resumed suspended process tree in-place.
                    }
                    else if (activeExec.UserRequestedPause || activeExec.Cts.IsCancellationRequested)
                    {
                        windingDownTask = activeExec.FinishedTask;
                    }
                    else
                    {
                        resumedInPlace = activeExec.CurrentRecord;
                    }
                }
            }
            else
            {
                _pendingQueue.TryGetValue(taskId, out alreadyPending);
            }
        }

        if (acquireSlot)
        {
            _concurrencyLimiter.AcquireUnchecked();
        }

        if (resumedInPlace is not null)
        {
            await _state.PersistAsync(resumedInPlace, ct).ConfigureAwait(false);
            return (true, resumedInPlace, null);
        }

        if (alreadyPending is not null)
        {
            return (true, alreadyPending.InitialRecord, null);
        }

        if (windingDownTask is not null)
        {
            await WaitShortForExitAsync(windingDownTask, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }

        TaskRecord? dbTask = await _db.GetTaskAsync(taskId, ct).ConfigureAwait(false);
        if (dbTask is null)
        {
            return (false, null, "Task not found");
        }

        return await RequeueExistingTaskAsync(
            dbTask,
            resetProgress: false,
            forceClearGuestOverride: false,
            isResume: true,
            ct).ConfigureAwait(false);
    }

    /// <param name="acceptRestrictedQuality">Download it with the best quality there is, even if YouTube holds back a better one.</param>
    public async Task<(bool Accepted, TaskRecord? UpdatedTask, string? ErrorMessage)> RetryTaskAsync(
        string taskId,
        CancellationToken ct = default,
        bool acceptRestrictedQuality = false)
    {
        await AbortActiveOrPendingAsync(taskId, suppressPersistence: false, ct).ConfigureAwait(false);

        TaskRecord? dbTask = await _db.GetTaskAsync(taskId, ct).ConfigureAwait(false);
        if (dbTask is null)
        {
            return (false, null, "Task not found");
        }

        string? outputDir = TryDeserializeOutputDirectory(dbTask.EffectiveIntentJson);
        StagingTransaction.CleanTaskSandboxQuietly(taskId, outputDir);
        if (dbTask.Artifacts.Count > 0)
        {
            await _db.ReplaceTaskArtifactsAsync(taskId, [], ct).ConfigureAwait(false);
        }

        return await RequeueExistingTaskAsync(
            dbTask with { Artifacts = [], CompletedAtMs = null },
            resetProgress: true,
            forceClearGuestOverride: true,
            isResume: false,
            ct,
            acceptRestrictedQuality).ConfigureAwait(false);
    }

    public async Task<(bool Accepted, TaskRecord? UpdatedTask)> CancelTaskAsync(
        string taskId,
        CancellationToken ct = default)
    {
        QueuedDownloadWork? removedPending = null;
        ActiveTaskExecution? activeExec = null;
        ManagedProcessController? procCtrl = null;
        Task? exitTask = null;

        lock (_lifecycleLock)
        {
            if (!_pendingQueue.Remove(taskId, out removedPending)
                && _activeTasks.TryGetValue(taskId, out activeExec))
            {
                lock (activeExec.StateLock)
                {
                    activeExec.UserRequestedPause = false;
                    activeExec.IsCancelledByUser = true;
                    activeExec.IsSuspended = false;
                    activeExec.Staging?.ClearPreserveForResume();
                    procCtrl = activeExec.ProcessController;
                    exitTask = activeExec.FinishedTask;
                }
            }
        }

        if (removedPending is not null)
        {
            StagingTransaction.CleanTaskSandboxQuietly(taskId, removedPending.Intent.OutputDirectory);
            TaskRecord cancelled = removedPending.InitialRecord with
            {
                Status = TaskStatusKind.Cancelled,
                StatusDetailCode = "cancelled_by_user",
                SpeedBytesPerSec = null,
                EtaSeconds = null,
                ActiveStreamKind = null,
                ActiveStreamIndex = null,
                ActiveStreamTotal = null,
                ActivePostProcessKind = null,
                UpdatedAtMs = TaskStateWriter.NowMs(),
            };
            await _state.PersistAsync(cancelled, ct).ConfigureAwait(false);
            return (true, cancelled);
        }

        if (activeExec is not null)
        {
            activeExec.Cancel();
            procCtrl?.KillTree();
            if (exitTask is not null)
            {
                await WaitShortForExitAsync(exitTask, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }

            TaskRecord? latest = await _db.GetTaskAsync(taskId, ct).ConfigureAwait(false);
            if (latest is not null)
            {
                return (true, latest);
            }

            TaskRecord fallbackCancelled = activeExec.CurrentRecord with
            {
                Status = TaskStatusKind.Cancelled,
                StatusDetailCode = "cancelled_by_user",
                SpeedBytesPerSec = null,
                EtaSeconds = null,
                ActiveStreamKind = null,
                ActiveStreamIndex = null,
                ActiveStreamTotal = null,
                ActivePostProcessKind = null,
                UpdatedAtMs = TaskStateWriter.NowMs(),
            };
            return (true, fallbackCancelled);
        }

        TaskRecord? dbTask = await _db.GetTaskAsync(taskId, ct).ConfigureAwait(false);
        if (dbTask is { Status: TaskStatusKind.Queued or TaskStatusKind.Extracting or TaskStatusKind.Downloading or TaskStatusKind.PostProcessing or TaskStatusKind.Paused or TaskStatusKind.Interrupted or TaskStatusKind.AttentionNeeded })
        {
            StagingTransaction.CleanTaskSandboxQuietly(taskId, TryDeserializeOutputDirectory(dbTask.EffectiveIntentJson));
            TaskRecord cancelled = dbTask with
            {
                Status = TaskStatusKind.Cancelled,
                StatusDetailCode = "cancelled_by_user",
                SpeedBytesPerSec = null,
                EtaSeconds = null,
                ActiveStreamKind = null,
                ActiveStreamIndex = null,
                ActiveStreamTotal = null,
                ActivePostProcessKind = null,
                UpdatedAtMs = TaskStateWriter.NowMs(),
            };
            await _state.PersistAsync(cancelled, ct).ConfigureAwait(false);
            return (true, cancelled);
        }

        return (false, dbTask);
    }

    public async Task AbortForRemovalAsync(
        string taskId,
        string? outputDirectoryHint = null,
        CancellationToken ct = default)
    {
        string? detectedDir = await AbortActiveOrPendingAsync(taskId, suppressPersistence: true, ct).ConfigureAwait(false);
        StagingTransaction.CleanTaskSandboxQuietly(taskId, outputDirectoryHint ?? detectedDir);
    }

    private async Task<string?> AbortActiveOrPendingAsync(
        string taskId,
        bool suppressPersistence,
        CancellationToken ct)
    {
        QueuedDownloadWork? removedPending = null;
        ActiveTaskExecution? activeExec = null;
        ManagedProcessController? procCtrl = null;
        Task? exitTask = null;
        string? outputDir = null;

        lock (_lifecycleLock)
        {
            if (_pendingQueue.Remove(taskId, out removedPending))
            {
                outputDir = removedPending.Intent.OutputDirectory;
            }
            else if (_activeTasks.TryGetValue(taskId, out activeExec))
            {
                lock (activeExec.StateLock)
                {
                    if (suppressPersistence)
                    {
                        activeExec.SuppressPersistence = true;
                    }

                    activeExec.UserRequestedPause = false;
                    activeExec.IsCancelledByUser = true;
                    activeExec.IsSuspended = false;
                    activeExec.Staging?.ClearPreserveForResume();
                    procCtrl = activeExec.ProcessController;
                    exitTask = activeExec.FinishedTask;
                    outputDir = activeExec.OutputDirectory;
                }
            }
        }

        if (activeExec is not null)
        {
            activeExec.Cancel();
            procCtrl?.KillTree();
            if (exitTask is not null)
            {
                await WaitShortForExitAsync(exitTask, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }
        }

        return outputDir;
    }

    private async Task<(bool Accepted, TaskRecord? UpdatedTask, string? ErrorMessage)> RequeueExistingTaskAsync(
        TaskRecord existing,
        bool resetProgress,
        bool forceClearGuestOverride,
        bool isResume,
        CancellationToken ct,
        bool acceptRestrictedQuality = false)
    {
        EffectiveIntent? intent = null;
        try
        {
            intent = JsonSerializer.Deserialize(existing.EffectiveIntentJson, AppJsonContext.Default.EffectiveIntent);
        }
        catch
        {
            intent = null;
        }

        if (intent is null)
        {
            return (false, existing, "Could not restore saved task intent.");
        }

        if (forceClearGuestOverride)
        {
            // The route settings stay those the task was created with; only what the failed run picked is undone.
            intent = intent with
            {
                ForceGuestMode = null,
                YtDlpCore = null,
                AcceptRestrictedQuality = intent.AcceptRestrictedQuality || acceptRestrictedQuality,
            };
        }

        ParsedUrlTarget target = UrlTargetParser.ParseSingle(existing.Url);
        if (!target.Accepted)
        {
            return (false, existing, target.RejectionCode ?? "Invalid task URL.");
        }

        if (forceClearGuestOverride)
        {
            // Retry uses the account chosen now: switching accounts is how a members-only or sign-in failure is fixed.
            AccountPlatformKind platform = target.Platform == PlatformKind.Twitter ? AccountPlatformKind.X : AccountPlatformKind.YouTube;
            intent = intent with { AccountProfileId = (await _auth.GetActiveProfileAsync(platform, ct).ConfigureAwait(false))?.ProfileId };
        }

        TaskRecord queued = existing with
        {
            NormalizedUrl = target.NormalizedUrl,
            Status = TaskStatusKind.Queued,
            StatusDetailCode = null,
            ProgressRatio = resetProgress ? 0.0 : existing.ProgressRatio,
            SpeedBytesPerSec = null,
            EtaSeconds = null,
            DownloadedBytes = resetProgress ? null : existing.DownloadedBytes,
            TotalBytes = resetProgress ? null : existing.TotalBytes,
            TotalBytesIsEstimate = !resetProgress && existing.TotalBytesIsEstimate,
            Streams = null,
            EffectiveIntentJson = JsonSerializer.Serialize(intent, AppJsonContext.Default.EffectiveIntent),
            DiagnosisJson = null,
            FailureLogPath = null,
            ActiveStreamKind = null,
            ActiveStreamIndex = null,
            ActiveStreamTotal = null,
            ActivePostProcessKind = null,
            UpdatedAtMs = TaskStateWriter.NowMs(),
        };

        await _db.UpsertTaskAsync(queued, ct).ConfigureAwait(false);
        _state.Notify(queued);

        var work = new QueuedDownloadWork(target, intent, queued, Media: null, Plan: null, IsResume: isResume)
        {
            ReadAgain = existing.StatusDetailCode == ContractCodeCatalog.QualityRestricted,
        };
        EnqueuePendingWork(work);
        return (true, queued, null);
    }

    private bool HasPendingWork()
    {
        lock (_lifecycleLock)
        {
            return _pendingQueue.Count > 0;
        }
    }

    private void EnqueuePendingWork(QueuedDownloadWork work)
    {
        lock (_lifecycleLock)
        {
            _pendingQueue[work.InitialRecord.Id] = work;
            _queue.Writer.TryWrite(work);
        }
    }

    private static bool TryResumeSuspendedExecutionLocked(
        ActiveTaskExecution exec,
        out TaskRecord? resumedRecord,
        out bool shouldAcquireSlot)
    {
        resumedRecord = null;
        shouldAcquireSlot = false;
        lock (exec.StateLock)
        {
            if (!exec.IsSuspended || !OperatingSystem.IsWindows())
            {
                return false;
            }

            if (exec.ProcessController is not { } controller || !controller.TryResume())
            {
                return false;
            }

            TaskStatusKind restoreStatus = exec.SuspendedFromStatus ?? TaskStatusKind.Downloading;
            exec.IsSuspended = false;
            exec.SuspendedFromStatus = null;
            exec.Tracker?.ResetTelemetryTimers();
            if (!exec.HoldsConcurrencySlot)
            {
                exec.HoldsConcurrencySlot = true;
                shouldAcquireSlot = true;
            }

            resumedRecord = exec.CurrentRecord with
            {
                Status = restoreStatus,
                StatusDetailCode = null,
                UpdatedAtMs = TaskStateWriter.NowMs(),
            };
            exec.CurrentRecord = resumedRecord;
            return true;
        }
    }

    private async Task DispatchLoopAsync(CancellationToken shutdownToken)
    {
        await foreach (QueuedDownloadWork work in _queue.Reader.ReadAllAsync(shutdownToken).ConfigureAwait(false))
        {
            bool stillPending;
            lock (_lifecycleLock)
            {
                stillPending = _pendingQueue.ContainsKey(work.InitialRecord.Id);
            }

            if (!stillPending)
            {
                continue;
            }

            await _gatekeeper.WaitIfPausedAsync(shutdownToken).ConfigureAwait(false);
            IDisposable? activityLease = _activity is not null
                ? await _activity.AcquireTopLevelLeaseAsync(shutdownToken).ConfigureAwait(false)
                : null;
            bool spawned = false;
            bool slotAcquired = false;
            try
            {
                await _concurrencyLimiter.WaitAsync(shutdownToken).ConfigureAwait(false);
                slotAcquired = true;

                ActiveTaskExecution? exec = null;
                QueuedDownloadWork? activeWork = null;
                lock (_lifecycleLock)
                {
                    if (_pendingQueue.Remove(work.InitialRecord.Id, out activeWork))
                    {
                        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
                        exec = new ActiveTaskExecution(
                            activeWork.InitialRecord,
                            linkedCts,
                            holdsConcurrencySlot: true,
                            isResume: activeWork.IsResume);
                        _activeTasks[activeWork.InitialRecord.Id] = exec;
                    }
                }

                if (exec is null || activeWork is null)
                {
                    // Paused, cancelled, or removed while waiting for concurrency slot.
                    continue;
                }

                // Pass CancellationToken.None so worker finally-cleanup ALWAYS runs and never leaks slots/leases.
                _ = Task.Run(
                    () => RunActiveWorkAsync(activeWork, exec, activityLease, shutdownToken),
                    CancellationToken.None);
                spawned = true;
            }
            finally
            {
                if (!spawned)
                {
                    if (slotAcquired)
                    {
                        _concurrencyLimiter.Release();
                    }

                    activityLease?.Dispose();
                }
            }
        }
    }

    private async Task RunActiveWorkAsync(
        QueuedDownloadWork work,
        ActiveTaskExecution exec,
        IDisposable? activityLease,
        CancellationToken shutdownToken)
    {
        using (_activity?.PushWorkerFlowScope())
        {
            await ExecuteWorkAsync(work, exec, activityLease, shutdownToken).ConfigureAwait(false);
        }
    }

    private async Task ExecuteWorkAsync(
        QueuedDownloadWork work,
        ActiveTaskExecution exec,
        IDisposable? activityLease,
        CancellationToken shutdownToken)
    {
        CancellationTokenSource linkedCts = exec.Cts;
        string runId = Guid.NewGuid().ToString("N")[..8];
        try
        {
            CancellationToken ct = linkedCts.Token;
            ct.ThrowIfCancellationRequested();

            RouteAttempts attempts = await Routes.PlanTaskAsync(work.Target, work.Intent, ct).ConfigureAwait(false);
            AutoRetryBudget retries = new(_settings.GetSnapshot().RetryBudget);
            QueuedDownloadWork? next = work;
            while (next is not null)
            {
                work = next;
                try
                {
                    next = await RunTaskAsync(work, exec, attempts, runId, shutdownToken, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (DiagnoseFailure(ex) is { } diagnosis && retries.Next(diagnosis) is { } wait)
                {
                    next = await WaitForRetryAsync(work, exec, attempts, diagnosis, wait, runId, ct).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (DiagnoseFailure(ex) is { } diagnosis)
        {
            TaskStatusKind status = diagnosis.Severity == DiagnosticSeverityKind.Recoverable
                ? TaskStatusKind.AttentionNeeded
                : TaskStatusKind.Failed;
            _observability.Log(
                status == TaskStatusKind.AttentionNeeded ? TraceLogLevel.Warning : TraceLogLevel.Error,
                "download.failed",
                $"[{diagnosis.Code}] {ex.Message}",
                taskId: work.InitialRecord.Id,
                runId: runId);
            lock (exec.StateLock)
            {
                exec.CurrentRecord = exec.CurrentRecord with
                {
                    DiagnosisJson = JsonSerializer.Serialize(diagnosis, AppJsonContext.Default.DiagnosisResult),
                };
            }

            await _state.PersistAsync(exec, status, diagnosis.Code).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await HandleCancellationOrPauseAsync(exec, exec.Staging, shutdownToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _observability.Log(TraceLogLevel.Error, "download.unhandled", ex.ToString(), taskId: work.InitialRecord.Id, runId: runId);
            // StatusDetailCode must stay a machine code; the exception text is in the log entry above.
            await _state.PersistAsync(exec, TaskStatusKind.Failed, "unhandled_exception").ConfigureAwait(false);
        }
        finally
        {
            bool releaseSlot = false;
            StagingTransaction? staging;
            lock (exec.StateLock)
            {
                exec.ProcessController = null;
                exec.Process = null;
                staging = exec.Staging;
                exec.Staging = null;
                exec.Tracker = null;
                exec.IsSuspended = false;
                if (exec.HoldsConcurrencySlot)
                {
                    exec.HoldsConcurrencySlot = false;
                    releaseSlot = true;
                }
            }

            staging?.Dispose();
            _activeTasks.TryRemove(work.InitialRecord.Id, out _);
            linkedCts.Dispose();
            if (releaseSlot)
            {
                _concurrencyLimiter.Release();
            }

            activityLease?.Dispose();
            if (_activeTasks.IsEmpty)
            {
                _ = TempOrphanCleaner.CleanOrphans(_paths);
                if (!HasPendingWork() && _shelf.TakeCount() is > 0 and int shelved)
                {
                    TasksShelved?.Invoke(shelved);
                }
            }

            exec.MarkFinished();
        }
    }

    /// <summary>Prepares, downloads and finishes a task. The caller handles cancellation and releases what the task holds.</summary>
    /// <returns>The task to run once more on the next route, or null when it has ended.</returns>
    private async Task<QueuedDownloadWork?> RunTaskAsync(
        QueuedDownloadWork work,
        ActiveTaskExecution exec,
        RouteAttempts attempts,
        string runId,
        CancellationToken shutdownToken,
        CancellationToken ct)
    {
        AppSettings settings = _settings.GetSnapshot();
        PreparedTaskPlan? prepared = await _planPreparer.PrepareAsync(work, exec, attempts, settings, runId, ct).ConfigureAwait(false);
        if (prepared is null)
        {
            return null;
        }

        (work, ExecutionPlan plan, CanonicalMedia? media, ResolvedExecutionAuth authState) = prepared;

        // Acquire global single-slot lock if frame-accurate precise clip re-encoding is needed.
        bool holdingPreciseSlot = false;
        if (plan.Clip.RequiresGlobalPreciseSlot)
        {
            await _state.PersistAsync(exec, TaskStatusKind.Queued, "waiting_precise_clip_slot").ConfigureAwait(false);
            await _preciseClipMutex.WaitAsync(ct).ConfigureAwait(false);
            holdingPreciseSlot = true;
        }

        double resumeRatio = work.IsResume ? work.InitialRecord.ProgressRatio : 0.0;
        var tracker = new StreamDownloadTracker(plan, media, initialProgressRatio: resumeRatio);

        try
        {
            StagingTransaction staging = StagingTransaction.OpenOrCreate(work.InitialRecord.Id, work.Intent.OutputDirectory, reuseExisting: work.IsResume);
            lock (exec.StateLock)
            {
                exec.Staging = staging;
                exec.Tracker = tracker;
                exec.OutputDirectory = work.Intent.OutputDirectory;
                if (!exec.UserRequestedPause && !exec.IsCancelledByUser && !exec.SuppressPersistence)
                {
                    exec.CurrentRecord = exec.CurrentRecord with
                    {
                        ActiveStreamKind = tracker.InitialStreamKind,
                        ActiveStreamIndex = tracker.InitialStreamIndex,
                        ActiveStreamTotal = tracker.InitialStreamTotal,
                        Streams = tracker.SnapshotStreams(),
                        ActivePostProcessKind = null,
                    };
                }
            }

            await _state.PersistAsync(exec, TaskStatusKind.Downloading, null).ConfigureAwait(false);

            IReadOnlyList<StagedArtifactCandidate> candidates = [];
            bool partsSkipped = false;
            if (plan.DeliveryMode == DeliveryMode.CoverOnly && plan.Cover.FetchSelectedCandidateDirectly)
            {
                lock (exec.StateLock)
                {
                    exec.CurrentRecord = exec.CurrentRecord with
                    {
                        ProgressRatio = tracker.EnterFinalAppPostProcess(),
                        ActivePostProcessKind = TaskPostProcessKind.MovingFiles,
                    };
                }

                await _state.PersistAsync(exec, TaskStatusKind.PostProcessing, "direct_cover_fetch").ConfigureAwait(false);
            }
            else
            {
                YtDlpDownloadResult run = await _ytDlpRun.RunAsync(
                    work,
                    exec,
                    attempts,
                    plan,
                    settings,
                    staging,
                    tracker,
                    Sessions,
                    DownloadRunnerOverride,
                    runId,
                    ct).ConfigureAwait(false);
                if (run.Outcome == YtDlpDownloadOutcome.Cancelled)
                {
                    await HandleCancellationOrPauseAsync(exec, staging, shutdownToken).ConfigureAwait(false);
                    return null;
                }

                if (run.Outcome == YtDlpDownloadOutcome.SwitchRoute)
                {
                    Routes.LogSwitch(attempts, runId);
                    return StartOver(work, exec, attempts);
                }

                if (run.Failure is not null)
                {
                    throw run.Failure;
                }

                candidates = run.Candidates;
                partsSkipped = run.PartsSkipped;
                authState = run.Auth;
            }

            lock (exec.StateLock)
            {
                if (!exec.UserRequestedPause && !exec.IsCancelledByUser && !exec.SuppressPersistence)
                {
                    exec.CurrentRecord = exec.CurrentRecord with
                    {
                        ProgressRatio = tracker.EnterFinalAppPostProcess(),
                        ActiveStreamKind = null,
                        ActiveStreamIndex = null,
                        ActiveStreamTotal = null,
                        ActivePostProcessKind = tracker.ResolveFinalPostProcessKind(exec.CurrentRecord.ActivePostProcessKind),
                    };
                }
            }

            await _state.PersistAsync(exec, TaskStatusKind.PostProcessing, null).ConfigureAwait(false);
            MediaMetadataPayload metaPayload = DescribeMedia(media);
            MediaMetadataPayload DescribeMedia(CanonicalMedia? known) => MediaMetadataPayload.From(
                known,
                work.Target.NormalizedUrl,
                work.Target.VideoId,
                audioOnly: plan.DeliveryMode == DeliveryMode.AudioOnly,
                writeTags: work.Intent.EmbedMetadata);

            void ShowPostProcessStep(TaskPostProcessKind step)
            {
                TaskRecord shown;
                lock (exec.StateLock)
                {
                    if (exec.IsSuspended || exec.UserRequestedPause || exec.IsCancelledByUser || exec.SuppressPersistence
                        || exec.CurrentRecord.Status != TaskStatusKind.PostProcessing
                        || exec.CurrentRecord.ActivePostProcessKind == step)
                    {
                        return;
                    }

                    exec.CurrentRecord = exec.CurrentRecord with { ActivePostProcessKind = step, UpdatedAtMs = TaskStateWriter.NowMs() };
                    shown = exec.CurrentRecord;
                }

                _state.Notify(shown);
            }

            PostProcessOutcome postOutcome = await _postProcessor.ExecuteAsync(
                plan,
                staging,
                candidates,
                metaPayload,
                ct,
                fallbackThumbnails: media?.Thumbnails,
                filenameTemplate: work.Intent.FilenameTemplate,
                allowCandidateFallback: work.Intent.Cover is CoverSelectionAuto,
                onStep: ShowPostProcessStep,
                facts: new DownloadFacts(
                    partsSkipped,
                    ExpectedSeconds: plan.Clip.Enabled || settings.CustomDownloadArgs.Length > 0 ? null : media?.Summary.DurationSeconds)).ConfigureAwait(false);

            if (plan.DeliveryMode == DeliveryMode.CoverOnly && postOutcome.FinalCandidates.Count == 0 && work.Media is not null)
            {
                _observability.Log(
                    TraceLogLevel.Warning,
                    "download.cover_retry",
                    $"Task {work.InitialRecord.Id}: direct cover fetch returned 0 valid artifacts; re-extracting media with bypassCache=true.",
                    taskId: work.InitialRecord.Id,
                    runId: runId);

                CanonicalMedia freshMedia = await _extractor.ExtractSingleAsync(
                    work.Target,
                    bypassCache: true,
                    flowId: runId,
                    forceGuestMode: work.Intent.ForceGuestMode,
                    accountProfileId: work.Intent.AccountProfileId,
                    core: DownloadRoutePolicy.ChooseCore(work.Intent, settings, authState.IsEffectiveGuest),
                    ct: ct).ConfigureAwait(false);
                ExecutionPlan freshPlan = _planPreparer.ResolvePlan(work, freshMedia, settings, authState);
                if (freshPlan.IsExecutable && freshPlan.Cover.FetchSelectedCandidateDirectly)
                {
                    postOutcome = await _postProcessor.ExecuteAsync(
                        freshPlan,
                        staging,
                        [],
                        DescribeMedia(freshMedia),
                        ct,
                        fallbackThumbnails: freshMedia.Thumbnails,
                        filenameTemplate: work.Intent.FilenameTemplate,
                        allowCandidateFallback: work.Intent.Cover is CoverSelectionAuto).ConfigureAwait(false);
                }
            }

            if (plan.DeliveryMode == DeliveryMode.CoverOnly && postOutcome.FinalCandidates.Count == 0)
            {
                string reason = postOutcome.Warnings.FirstOrDefault() ?? "cover_download_failed";
                _observability.Log(
                    TraceLogLevel.Error,
                    "download.cover_failed",
                    reason,
                    taskId: work.InitialRecord.Id,
                    runId: runId);
                await _state.PersistAsync(exec, TaskStatusKind.Failed, "cover_download_failed").ConfigureAwait(false);
                return null;
            }

            ShowPostProcessStep(TaskPostProcessKind.MovingFiles);
            IReadOnlyList<ArtifactManifestEntry> committed = staging.Commit(postOutcome.FinalCandidates);
            if (postOutcome.Warnings.Count > 0)
            {
                _observability.Log(
                    TraceLogLevel.Warning,
                    "download.degraded",
                    string.Join("; ", postOutcome.Warnings),
                    taskId: work.InitialRecord.Id,
                    runId: runId);
            }
            string? detailCode = postOutcome.Warnings.Count > 0 ? $"degraded:{postOutcome.Warnings[0]}" : null;
            lock (exec.StateLock)
            {
                exec.CurrentRecord = exec.CurrentRecord with
                {
                    ProgressRatio = 1.0,
                    SpeedBytesPerSec = null,
                    EtaSeconds = 0,
                    ActiveStreamKind = null,
                    ActiveStreamIndex = null,
                    ActiveStreamTotal = null,
                    ActivePostProcessKind = null,
                    CompletedAtMs = TaskStateWriter.NowMs(),
                    Artifacts = committed,
                    Streams = null,
                };
            }

            await _state.PersistAsync(exec, TaskStatusKind.Completed, detailCode, forcePersist: true).ConfigureAwait(false);
            await Routes.RememberAsync(work.Target, attempts, work.Intent.AccountProfileId, ct).ConfigureAwait(false);
            return null;
        }
        finally
        {
            if (holdingPreciseSlot)
            {
                _preciseClipMutex.Release();
            }
        }
    }

    /// <returns>Why a task failed, or null for errors in the program itself.</returns>
    private DiagnosisResult? DiagnoseFailure(Exception failure) => failure switch
    {
        ExtractionException ex => ex.Diagnosis,
        InvalidDataException => _diagnostics.Diagnose(0, DownloadedFileCheck.IncompleteMessage, phase: "postprocess"),
        _ => null,
    };

    /// <summary>Waits, then keeps what was downloaded so far unless that is what is broken.</summary>
    private async Task<QueuedDownloadWork> WaitForRetryAsync(
        QueuedDownloadWork work,
        ActiveTaskExecution exec,
        RouteAttempts attempts,
        DiagnosisResult diagnosis,
        TimeSpan wait,
        string runId,
        CancellationToken ct)
    {
        _observability.Log(
            TraceLogLevel.Warning,
            "download.auto_retry",
            $"[{diagnosis.Code}] Trying again in {wait.TotalSeconds:0} s.",
            taskId: work.InitialRecord.Id,
            runId: runId);
        await _state.PersistAsync(exec, TaskStatusKind.Queued, "waiting_auto_retry").ConfigureAwait(false);
        await RetryDelay(wait, ct).ConfigureAwait(false);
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
    private static QueuedDownloadWork StartOver(QueuedDownloadWork work, ActiveTaskExecution exec, RouteAttempts attempts)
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

    private async Task HandleCancellationOrPauseAsync(
        ActiveTaskExecution exec,
        StagingTransaction? staging,
        CancellationToken shutdownToken)
    {
        bool suppress;
        bool userPause;
        TaskStatusKind currentStatus;
        lock (exec.StateLock)
        {
            suppress = exec.SuppressPersistence;
            userPause = exec.UserRequestedPause;
            currentStatus = exec.CurrentRecord.Status;
        }

        if (suppress)
        {
            staging?.ClearPreserveForResume();
            return;
        }

        if (shutdownToken.IsCancellationRequested && !exec.IsCancelledByUser)
        {
            staging?.PreserveForResume();
            string code = currentStatus switch
            {
                TaskStatusKind.Extracting => "interrupted_during_extract",
                TaskStatusKind.PostProcessing => "interrupted_during_postprocess",
                _ => "interrupted_during_download",
            };
            await _state.PersistAsync(exec, TaskStatusKind.Interrupted, code, forcePersist: true).ConfigureAwait(false);
            return;
        }

        if (userPause)
        {
            staging?.PreserveForResume();
            await _state.PersistAsync(exec, TaskStatusKind.Paused, "paused_by_user", forcePersist: true).ConfigureAwait(false);
            return;
        }

        staging?.ClearPreserveForResume();
        await _state.PersistAsync(exec, TaskStatusKind.Cancelled, "cancelled_by_user", forcePersist: true).ConfigureAwait(false);
    }

    private static async Task WaitShortForExitAsync(Task task, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            await task.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort bounded wait for task unwind.
        }
    }

    private static string? TryDeserializeOutputDirectory(string? intentJson)
    {
        if (string.IsNullOrWhiteSpace(intentJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(intentJson, AppJsonContext.Default.EffectiveIntent)?.OutputDirectory;
        }
        catch
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        lock (_lifecycleLock)
        {
            _pendingQueue.Clear();
        }

        _shutdownCts.Cancel();
        Task[] activeExitTasks = [];
        ManagedProcessController?[] activeControllers = [];
        lock (_lifecycleLock)
        {
            activeExitTasks = _activeTasks.Values.Select(e => e.FinishedTask).ToArray();
            activeControllers = _activeTasks.Values.Select(e => e.ProcessController).ToArray();
        }

        foreach (ManagedProcessController? ctrl in activeControllers)
        {
            ctrl?.KillTree();
        }

        foreach (ActiveTaskExecution exec in _activeTasks.Values)
        {
            if (exec.Process is { } p)
            {
                ManagedProcessRunner.TryKillProcessTree(p);
            }

            exec.Cancel();
        }

        try
        {
            await _dispatcherTask.ConfigureAwait(false);
            if (activeExitTasks.Length > 0)
            {
                await Task.WhenAll(activeExitTasks).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
        }
        catch
        {
            // Shutdown tolerance.
        }

        _shutdownCts.Dispose();
        _concurrencyLimiter.Dispose();
        _preciseClipMutex.Dispose();
    }

    private sealed class DynamicConcurrencyLimiter(int maxConcurrent) : IDisposable
    {
        private readonly Lock _lock = new();
        private readonly Queue<TaskCompletionSource> _waiters = new();
        private int _maxConcurrent = Math.Clamp(maxConcurrent, 1, 6);
        private int _inUse;
        private bool _disposed;

        public int CurrentMax
        {
            get { lock (_lock) { return _maxConcurrent; } }
        }

        public Task WaitAsync(CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return Task.FromCanceled(ct);
            }

            TaskCompletionSource tcs;
            lock (_lock)
            {
                if (_disposed)
                {
                    return Task.FromCanceled(new CancellationToken(canceled: true));
                }

                if (_inUse < _maxConcurrent)
                {
                    _inUse++;
                    return Task.CompletedTask;
                }

                tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Enqueue(tcs);
            }

            return ct.CanBeCanceled ? WaitWithCancellationAsync(tcs, ct) : tcs.Task;
        }

        public void AcquireUnchecked()
        {
            lock (_lock)
            {
                if (!_disposed)
                {
                    _inUse++;
                }
            }
        }

        public void Release()
        {
            lock (_lock)
            {
                if (_inUse > 0)
                {
                    _inUse--;
                }

                DrainWakeupsLocked();
            }
        }

        public void SetMaxConcurrency(int maxConcurrent)
        {
            lock (_lock)
            {
                _maxConcurrent = Math.Clamp(maxConcurrent, 1, 6);
                DrainWakeupsLocked();
            }
        }

        public void Dispose()
        {
            List<TaskCompletionSource> remaining = [];
            lock (_lock)
            {
                _disposed = true;
                while (_waiters.Count > 0)
                {
                    remaining.Add(_waiters.Dequeue());
                }
            }

            foreach (TaskCompletionSource tcs in remaining)
            {
                tcs.TrySetCanceled();
            }
        }

        private void DrainWakeupsLocked()
        {
            if (_disposed)
            {
                return;
            }

            while (_inUse < _maxConcurrent && _waiters.Count > 0)
            {
                TaskCompletionSource waiter = _waiters.Dequeue();
                if (waiter.Task.IsCompleted)
                {
                    continue;
                }

                if (waiter.TrySetResult())
                {
                    _inUse++;
                }
            }
        }

        private static async Task WaitWithCancellationAsync(TaskCompletionSource tcs, CancellationToken ct)
        {
            using CancellationTokenRegistration reg = ct.Register(
                static state => ((TaskCompletionSource)state!).TrySetCanceled(),
                tcs);
            await tcs.Task.ConfigureAwait(false);
        }
    }
}

public readonly record struct StreamProgressSnapshot(
    TaskStreamKind? StreamKind,
    int? StreamIndex,
    int? StreamTotal,
    double GlobalRatio,
    double? SpeedBytesPerSec = null,
    int? EtaSeconds = null,
    long? DownloadedBytes = null,
    long? TotalBytes = null,
    bool TotalBytesIsEstimate = false,
    IReadOnlyList<TaskStreamProgress>? Streams = null);

public readonly record struct PostProcessProgressSnapshot(
    bool IsPreDownloadAuxiliary,
    TaskStreamKind? StreamKind,
    TaskPostProcessKind? PostProcessKind,
    double GlobalRatio);

/// <summary>
/// Keeps separate books for every stream (video, audio 1..N, muxed, subtitle, cover) and reports their
/// sums, so the task shows the same totals whether yt-dlp downloads the streams one after another or
/// side by side with interleaved progress lines (SABR). The task ratio never moves backwards.
/// </summary>
public sealed class StreamDownloadTracker
{
    public const double TelemetryHoldWindowSeconds = 8.0;

    /// <summary>A stream that reported no speed for this long no longer adds to the combined speed.</summary>
    private const double StreamSpeedFreshSeconds = 3.0;

    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".vtt", ".srt", ".ass", ".ssa", ".lrc", ".ttml", ".srv1", ".srv2", ".srv3", ".json3",
    };

    private static readonly HashSet<string> CoverExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".avif",
    };

    private static readonly HashSet<string> AudioOnlyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".m4a", ".opus", ".ogg", ".oga", ".mp3", ".flac", ".wav", ".aac", ".mka", ".weba",
    };

    private readonly CanonicalMedia? _media;
    private readonly string? _videoFormatId;
    private readonly bool _videoHasBundledAudio;
    private readonly bool _hasVideo;
    private readonly bool _hasAudio;
    private readonly bool _hasSplitAudio;
    private readonly double _videoCeiling;
    private readonly List<string> _planAudioIds;
    private readonly HashSet<string> _planAudioIdSet;
    private readonly List<string> _seenAudioIds = [];
    private readonly HashSet<string> _finishedAudioKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly DeliveryMode _deliveryMode;
    private readonly bool _extractAudio;
    private readonly bool _isPreciseClip;
    private readonly bool _appWritesAfterDownload;
    private readonly Lock _telemetryLock = new();
    private double _maxRatio;
    private bool _videoFinished;
    private bool _primaryMediaCompleted;
    private readonly List<StreamBook> _books = [];
    private StreamBook? _lastLead;
    private double? _heldSpeedBps;
    private bool _hasLastSpeedTick;
    private long _lastSpeedTicks;
    private int? _lastEtaSeconds;
    private bool _hasLastEtaTick;
    private long _lastEtaTicks;

    public StreamDownloadTracker(ExecutionPlan plan, CanonicalMedia? media, double initialProgressRatio = 0.0)
    {
        _media = media;
        _deliveryMode = plan.DeliveryMode;
        _extractAudio = plan.CliSpec.ExtractAudio;
        _isPreciseClip = plan.Clip is { Enabled: true, Mode: ClipPrecisionMode.Precise };
        _appWritesAfterDownload = plan.PostProcessSteps.Any(p => p.Owner
            is ActionOwner.AppFfmpegLoudnorm or ActionOwner.AppAtomicParsley or ActionOwner.AppFfmpegMetadata or ActionOwner.AppAtlNet);
        _videoFormatId = plan.Video.SelectedFormatId;
        _planAudioIds = [.. plan.Audio.SelectedFormatIds];
        _planAudioIdSet = new HashSet<string>(_planAudioIds, StringComparer.OrdinalIgnoreCase);

        VideoStreamFact? selectedVideo = !string.IsNullOrWhiteSpace(_videoFormatId)
            ? media?.VideoStreams.FirstOrDefault(v => string.Equals(v.FormatId, _videoFormatId, StringComparison.OrdinalIgnoreCase))
            : null;
        _videoHasBundledAudio = selectedVideo?.HasBundledAudio == true;

        _hasVideo = plan.Video.Enabled;
        _hasAudio = plan.Audio.Enabled || _planAudioIds.Count > 0;
        _hasSplitAudio = _hasVideo && _hasAudio && !_videoHasBundledAudio;
        PostProcessCeiling = _hasSplitAudio ? 0.96 : 0.95;
        _videoCeiling = ComputeVideoCeiling(selectedVideo, media, _planAudioIds, _hasSplitAudio, PostProcessCeiling);
        _maxRatio = Math.Clamp(initialProgressRatio, 0.0, PostProcessCeiling);

        int audioTotal = Math.Max(_planAudioIds.Count, _hasAudio ? 1 : 0);
        if (_deliveryMode == DeliveryMode.SubtitleOnly)
        {
            InitialStreamKind = TaskStreamKind.Subtitle;
        }
        else if (_deliveryMode == DeliveryMode.CoverOnly)
        {
            InitialStreamKind = TaskStreamKind.Cover;
        }
        else if (_deliveryMode == DeliveryMode.AudioOnly)
        {
            InitialStreamKind = TaskStreamKind.Audio;
            if (audioTotal > 1)
            {
                InitialStreamIndex = 1;
                InitialStreamTotal = audioTotal;
            }
        }
        else if (_hasVideo)
        {
            InitialStreamKind = _videoHasBundledAudio ? TaskStreamKind.Muxed : TaskStreamKind.Video;
        }

        if (_deliveryMode is not (DeliveryMode.SubtitleOnly or DeliveryMode.CoverOnly))
        {
            // A clip downloads only part of each stream, so the listed full sizes do not apply.
            bool sizesApply = !plan.Clip.Enabled;
            if (_hasVideo)
            {
                _books.Add(new StreamBook(
                    _videoHasBundledAudio ? TaskStreamKind.Muxed : TaskStreamKind.Video,
                    1,
                    sizesApply ? selectedVideo?.SizeBytes : null,
                    selectedVideo?.SizeKind == FileSizeKind.Exact));
            }

            if (_hasAudio && !_videoHasBundledAudio)
            {
                for (int i = 0; i < Math.Max(1, _planAudioIds.Count); i++)
                {
                    string? id = i < _planAudioIds.Count ? _planAudioIds[i] : null;
                    AudioStreamFact? fact = id is null
                        ? null
                        : media?.AudioStreams.FirstOrDefault(x => string.Equals(x.FormatId, id, StringComparison.OrdinalIgnoreCase));
                    _books.Add(new StreamBook(
                        TaskStreamKind.Audio,
                        i + 1,
                        sizesApply ? fact?.SizeBytes : null,
                        fact?.SizeKind == FileSizeKind.Exact));
                }
            }
        }
    }

    public TaskStreamKind? InitialStreamKind { get; }
    public int? InitialStreamIndex { get; }
    public int? InitialStreamTotal { get; }
    public double PostProcessCeiling { get; }
    public bool HasPrimaryMedia => _hasVideo || _hasAudio;
    public bool IsPrimaryMediaCompleted => CheckPrimaryMediaCompleted();

    public void ResetTelemetryTimers()
    {
        lock (_telemetryLock)
        {
            foreach (StreamBook book in _books)
            {
                book.ResetSpeed();
            }

            _heldSpeedBps = null;
            _hasLastSpeedTick = false;
            _lastSpeedTicks = 0;
            _lastEtaSeconds = null;
            _hasLastEtaTick = false;
            _lastEtaTicks = 0;
        }
    }

    public StreamProgressSnapshot ObserveDownload(DownloadProgressUpdate prog, long? timestampTicks = null)
    {
        long nowTicks = timestampTicks ?? Stopwatch.GetTimestamp();
        lock (_telemetryLock)
        {
            return ObserveDownloadCore(prog, nowTicks);
        }
    }

    /// <summary>Current per-stream numbers, in plan order.</summary>
    public IReadOnlyList<TaskStreamProgress> SnapshotStreams()
    {
        lock (_telemetryLock)
        {
            return BuildStreamList();
        }
    }

    private StreamProgressSnapshot ObserveDownloadCore(DownloadProgressUpdate prog, long nowTicks)
    {
        TaskStreamKind? kind = ClassifyStreamKind(prog);
        bool isStreamFinished = string.Equals(prog.Stage, "postprocessing", StringComparison.Ordinal);
        double streamRatio = isStreamFinished ? 1.0 : Math.Clamp(prog.Ratio, 0.0, 1.0);

        if (HasPrimaryMedia && kind is TaskStreamKind.Subtitle or TaskStreamKind.Cover)
        {
            if (_lastLead is not null)
            {
                // A subtitle that arrives while video/audio is under way must not replace their numbers.
                return BuildSnapshot(_lastLead, prog, rawSpeedSeen: false, bytesAdvanced: false, nowTicks);
            }

            // Pre-download extras stay small while the video/audio work still remains.
            _maxRatio = Math.Max(_maxRatio, streamRatio * 0.02);
            return new StreamProgressSnapshot(kind, null, null, _maxRatio);
        }

        int audioIdx = 1;
        if (kind == TaskStreamKind.Audio)
        {
            (audioIdx, _) = TrackAudioStream(prog.FormatId);
            if (isStreamFinished)
            {
                _finishedAudioKeys.Add(!string.IsNullOrWhiteSpace(prog.FormatId) ? prog.FormatId.Trim() : $"#{audioIdx}");
            }
        }

        if (kind is TaskStreamKind.Video or TaskStreamKind.Muxed && isStreamFinished)
        {
            _videoFinished = true;
        }

        StreamBook book = FindOrAddBook(kind, audioIdx, prog);
        (bool rawSpeedSeen, bool bytesAdvanced) = book.Observe(prog, streamRatio, isStreamFinished, nowTicks);
        return BuildSnapshot(book, prog, rawSpeedSeen, bytesAdvanced, nowTicks);
    }

    private StreamBook FindOrAddBook(TaskStreamKind? kind, int audioIndex, DownloadProgressUpdate prog)
    {
        StreamBook? book;
        if (kind == TaskStreamKind.Audio)
        {
            book = _books.Find(b => b.Kind == TaskStreamKind.Audio && b.Index == audioIndex);
        }
        else if (kind is TaskStreamKind.Video or TaskStreamKind.Muxed)
        {
            book = _books.Find(b => b.Kind is TaskStreamKind.Video or TaskStreamKind.Muxed);
        }
        else
        {
            // Subtitle-only and cover-only tasks: one book per file.
            string file = prog.FileName ?? prog.FormatId ?? string.Empty;
            book = _books.Find(b => b.Kind == kind && string.Equals(b.FileKey, file, StringComparison.OrdinalIgnoreCase));
            if (book is null)
            {
                book = new StreamBook(kind, _books.Count + 1, null, false) { FileKey = file };
                _books.Add(book);
            }

            return book;
        }

        if (book is null)
        {
            book = new StreamBook(kind, audioIndex, null, false);
            _books.Add(book);
        }

        return book;
    }

    private StreamProgressSnapshot BuildSnapshot(
        StreamBook observed,
        DownloadProgressUpdate prog,
        bool rawSpeedSeen,
        bool bytesAdvanced,
        long nowTicks)
    {
        bool completed = CheckPrimaryMediaCompleted();
        _maxRatio = Math.Max(_maxRatio, CombineRatio(observed));

        // The first unfinished stream names the task's activity. Side-by-side streams report in turns;
        // following the latest line would make the label flicker.
        StreamBook lead = _books.Find(b => b.IsStarted && !b.IsFinished) ?? observed;
        _lastLead = lead;

        long? downloaded = null;
        long? total = null;
        bool estimated = false;
        bool anyTotalMissing = false;
        bool videoTotalMissing = false;
        foreach (StreamBook b in _books)
        {
            if (b.DownloadedBytes is { } d)
            {
                downloaded = (downloaded ?? 0) + d;
            }

            (long? bookTotal, bool bookEstimated) = b.ResolveTotal();
            if (bookTotal is > 0)
            {
                total = (total ?? 0) + bookTotal.Value;
                estimated |= bookEstimated;
            }
            else
            {
                anyTotalMissing = true;
                videoTotalMissing |= b.Kind is TaskStreamKind.Video or TaskStreamKind.Muxed;
            }
        }

        if (videoTotalMissing)
        {
            // The audio size alone would badly understate the task.
            total = null;
        }

        estimated = total.HasValue && (estimated || anyTotalMissing);

        double? speed = ResolveSpeed(completed, nowTicks);
        int? eta = ResolveEta(completed, prog, speed, downloaded, total, rawSpeedSeen || bytesAdvanced, nowTicks);

        int audioTotal = _books.Count(b => b.Kind == TaskStreamKind.Audio);
        bool showIndex = lead.Kind == TaskStreamKind.Audio && audioTotal > 1;
        return new StreamProgressSnapshot(
            lead.Kind,
            showIndex ? lead.Index : null,
            showIndex ? audioTotal : null,
            _maxRatio,
            speed,
            eta,
            downloaded,
            total,
            estimated,
            BuildStreamList());
    }

    private List<TaskStreamProgress> BuildStreamList()
    {
        int audioTotal = _books.Count(b => b.Kind == TaskStreamKind.Audio);
        List<TaskStreamProgress> list = new(_books.Count);
        foreach (StreamBook b in _books)
        {
            if (b.Kind is not (TaskStreamKind.Video or TaskStreamKind.Audio or TaskStreamKind.Muxed))
            {
                continue;
            }

            (long? total, bool estimated) = b.ResolveTotal();
            list.Add(new TaskStreamProgress(
                b.Kind.Value,
                b.Kind == TaskStreamKind.Audio && audioTotal > 1 ? b.Index : null,
                b.DownloadedBytes,
                total,
                estimated,
                b.DisplayRatio(),
                b.IsStarted,
                b.IsFinished));
        }

        return list;
    }

    private double? ResolveSpeed(bool completed, long nowTicks)
    {
        if (completed)
        {
            return null;
        }

        double sum = 0;
        foreach (StreamBook b in _books)
        {
            if (!b.IsFinished && b.SpeedBps is > 0)
            {
                if (TicksToSeconds(nowTicks - b.LastSpeedTicks) <= StreamSpeedFreshSeconds)
                {
                    sum += b.SpeedBps.Value;
                }

                if (!_hasLastSpeedTick || b.LastSpeedTicks > _lastSpeedTicks)
                {
                    _lastSpeedTicks = b.LastSpeedTicks;
                    _hasLastSpeedTick = true;
                }
            }
        }

        if (sum > 0)
        {
            _heldSpeedBps = sum;
        }
        else if (!_hasLastSpeedTick || TicksToSeconds(nowTicks - _lastSpeedTicks) > TelemetryHoldWindowSeconds)
        {
            _heldSpeedBps = null;
            _hasLastSpeedTick = false;
            foreach (StreamBook b in _books)
            {
                b.ClearSpeed();
            }
        }

        return _heldSpeedBps;
    }

    private int? ResolveEta(
        bool completed,
        DownloadProgressUpdate prog,
        double? speed,
        long? downloaded,
        long? total,
        bool hasFreshInput,
        long nowTicks)
    {
        if (completed)
        {
            return null;
        }

        int? raw = null;
        if ((hasFreshInput || !_lastEtaSeconds.HasValue) && speed is > 0 && total is > 0 && downloaded is >= 0)
        {
            raw = (int)Math.Round(Math.Max(0, total.Value - downloaded.Value) / speed.Value);
        }
        else if (total is null && prog.EtaSeconds is > 0)
        {
            raw = prog.EtaSeconds;
        }

        double sinceLast = _hasLastEtaTick ? TicksToSeconds(nowTicks - _lastEtaTicks) : 0.0;
        if (raw.HasValue)
        {
            if (_lastEtaSeconds.HasValue)
            {
                double adjustedPrev = Math.Max(0.0, _lastEtaSeconds.Value - sinceLast);
                raw = Math.Abs(raw.Value - adjustedPrev) > 2.0
                    ? (int)Math.Max(0, Math.Round(adjustedPrev * 0.6 + raw.Value * 0.4))
                    : raw;
            }

            _lastEtaSeconds = raw;
            _lastEtaTicks = nowTicks;
            _hasLastEtaTick = true;
            return raw;
        }

        if (_lastEtaSeconds.HasValue && _hasLastEtaTick && sinceLast <= TelemetryHoldWindowSeconds)
        {
            return Math.Max(0, _lastEtaSeconds.Value - (int)Math.Floor(sinceLast));
        }

        _lastEtaSeconds = null;
        _hasLastEtaTick = false;
        return null;
    }

    /// <summary>Numbers of one stream.</summary>
    private sealed class StreamBook(TaskStreamKind? kind, int index, long? plannedBytes, bool plannedIsExact)
    {
        private long? _reportedTotal;
        private bool _reportedIsEstimate;
        private double _ratio;
        private bool _hasAnchor;
        private long _anchorBytes;
        private long _anchorTicks;

        public TaskStreamKind? Kind { get; } = kind;
        public int Index { get; } = index;
        public string? FileKey { get; init; }
        public long? DownloadedBytes { get; private set; }
        public bool IsStarted { get; private set; }
        public bool IsFinished { get; private set; }
        public double? SpeedBps { get; private set; }
        public long LastSpeedTicks { get; private set; }

        public double Ratio => IsFinished ? 1.0 : _ratio;

        /// <summary>
        /// Exact sizes win over yt-dlp's running estimate, which wobbles with every fragment.
        /// </summary>
        public (long? Total, bool IsEstimate) ResolveTotal()
        {
            long? total;
            bool estimate;
            if (_reportedTotal is > 0 && !_reportedIsEstimate)
            {
                (total, estimate) = (_reportedTotal, false);
            }
            else if (plannedBytes is > 0 && plannedIsExact)
            {
                (total, estimate) = (plannedBytes, false);
            }
            else if (_reportedTotal is > 0)
            {
                (total, estimate) = (_reportedTotal, true);
            }
            else
            {
                (total, estimate) = (plannedBytes is > 0 ? plannedBytes : null, true);
            }

            if (total is null)
            {
                return (null, false);
            }

            return (Math.Max(total.Value, DownloadedBytes ?? 0), estimate);
        }

        public double DisplayRatio()
        {
            if (IsFinished)
            {
                return 1.0;
            }

            (long? total, _) = ResolveTotal();
            return total is > 0 && DownloadedBytes is { } done
                ? Math.Clamp((double)done / total.Value, 0.0, 1.0)
                : _ratio;
        }

        public (bool RawSpeedSeen, bool BytesAdvanced) Observe(
            DownloadProgressUpdate prog,
            double ratio,
            bool finished,
            long nowTicks)
        {
            IsStarted = true;
            _ratio = ratio;
            long? before = DownloadedBytes;

            if (prog.TotalBytes is > 0)
            {
                _reportedTotal = prog.TotalBytes;
                _reportedIsEstimate = prog.TotalBytesIsEstimate;
            }

            if (prog.DownloadedBytes is >= 0)
            {
                DownloadedBytes = Math.Max(DownloadedBytes ?? 0, prog.DownloadedBytes.Value);
            }

            if (finished)
            {
                // A file left complete by an earlier run reports "finished" without a byte count.
                DownloadedBytes ??= ResolveTotal().Total;
                if (DownloadedBytes is > 0)
                {
                    _reportedTotal = DownloadedBytes;
                    _reportedIsEstimate = false;
                }

                IsFinished = true;
                ClearSpeed();
                return (false, DownloadedBytes != before);
            }

            bool advanced = DownloadedBytes is > 0 && (before is null || DownloadedBytes > before);
            double? raw = ReadSpeed(prog, nowTicks);
            if (raw is > 0)
            {
                SpeedBps = SpeedBps is > 0 ? SpeedBps.Value * 0.65 + raw.Value * 0.35 : raw.Value;
                LastSpeedTicks = nowTicks;
            }

            return (raw is > 0, advanced);
        }

        public void ClearSpeed()
        {
            SpeedBps = null;
            LastSpeedTicks = 0;
        }

        public void ResetSpeed()
        {
            ClearSpeed();
            _hasAnchor = false;
        }

        /// <summary>yt-dlp's own speed, or the byte growth since the last anchor when it gives none.</summary>
        private double? ReadSpeed(DownloadProgressUpdate prog, long nowTicks)
        {
            bool reported = prog.SpeedBytesPerSec is > 0 && double.IsFinite(prog.SpeedBytesPerSec.Value);
            if (DownloadedBytes is not { } bytes)
            {
                return reported ? prog.SpeedBytesPerSec : null;
            }

            if (!_hasAnchor)
            {
                SetAnchor(bytes, nowTicks);
                return reported ? prog.SpeedBytesPerSec : null;
            }

            double seconds = TicksToSeconds(nowTicks - _anchorTicks);
            if (reported)
            {
                if (seconds >= 1.0)
                {
                    SetAnchor(bytes, nowTicks);
                }

                return prog.SpeedBytesPerSec;
            }

            long delta = bytes - _anchorBytes;
            if (delta > 0 && seconds >= 0.30)
            {
                if (seconds >= 1.0)
                {
                    SetAnchor(bytes, nowTicks);
                }

                return delta / seconds;
            }

            if (seconds >= TelemetryHoldWindowSeconds)
            {
                SetAnchor(bytes, nowTicks);
            }

            return null;
        }

        private void SetAnchor(long bytes, long ticks)
        {
            _hasAnchor = true;
            _anchorBytes = bytes;
            _anchorTicks = ticks;
        }
    }

    private static double TicksToSeconds(long deltaTicks) =>
        Math.Max(0.0, (double)deltaTicks / Stopwatch.Frequency);

    public PostProcessProgressSnapshot ObservePostProcess(TaskPostProcessKind? ppKind, bool isFinished)
    {
        if (IsPostDownloadExclusivePostProcessor(ppKind))
        {
            _primaryMediaCompleted = true;
        }

        if (HasPrimaryMedia && !CheckPrimaryMediaCompleted())
        {
            // Keep pre-download auxiliary conversion (e.g. ThumbnailsConvertor / SubtitlesConvertor)
            // bounded at <= 2% so primary video/audio progress is never locked to 98%.
            TaskStreamKind? displayKind = isFinished
                ? InitialStreamKind
                : ppKind switch
                {
                    TaskPostProcessKind.ConvertingThumbnail => TaskStreamKind.Cover,
                    TaskPostProcessKind.ConvertingSubtitles => TaskStreamKind.Subtitle,
                    _ => InitialStreamKind,
                };
            _maxRatio = Math.Max(_maxRatio, isFinished ? 0.02 : 0.01);
            return new PostProcessProgressSnapshot(
                IsPreDownloadAuxiliary: true,
                StreamKind: displayKind,
                PostProcessKind: null,
                GlobalRatio: _maxRatio);
        }

        _primaryMediaCompleted = true;
        TaskPostProcessKind effectiveKind = ppKind ?? FallbackPostProcessKind();
        double ratio = isFinished ? AdvancePostProcessStepFinished() : EnterPostProcessStep();
        return new PostProcessProgressSnapshot(
            IsPreDownloadAuxiliary: false,
            StreamKind: null,
            PostProcessKind: effectiveKind,
            GlobalRatio: ratio);
    }

    public double UpdateClipping(double clipRatio)
    {
        double clamped = Math.Clamp(clipRatio, 0.0, 1.0);
        double mapped = clamped * PostProcessCeiling;
        _maxRatio = Math.Max(_maxRatio, mapped);
        return _maxRatio;
    }

    public double EnterPostProcessStep()
    {
        double start = Math.Max(PostProcessCeiling, _maxRatio);
        _maxRatio = Math.Min(0.985, Math.Max(start, PostProcessCeiling + 0.01));
        return _maxRatio;
    }

    public double AdvancePostProcessStepFinished()
    {
        _maxRatio = Math.Min(0.99, Math.Max(_maxRatio, PostProcessCeiling + 0.02));
        return _maxRatio;
    }

    public double EnterFinalAppPostProcess()
    {
        _maxRatio = Math.Max(_maxRatio, 0.985);
        return _maxRatio;
    }

    public TaskPostProcessKind FallbackPostProcessKind() =>
        _isPreciseClip ? TaskPostProcessKind.ClippingPrecise
        : _deliveryMode == DeliveryMode.AudioOnly && _extractAudio ? TaskPostProcessKind.ExtractingAudio
        : _hasSplitAudio ? TaskPostProcessKind.Merging
        : TaskPostProcessKind.MovingFiles;

    /// <summary>
    /// yt-dlp moves its files before the app writes cover and metadata. Showing that move as the last
    /// step ("saving") would make the steps run backwards afterwards.
    /// </summary>
    public TaskPostProcessKind? ToDisplayedPostProcessKind(TaskPostProcessKind? reported, TaskPostProcessKind? current) =>
        reported == TaskPostProcessKind.MovingFiles && _appWritesAfterDownload
            ? current ?? TaskPostProcessKind.EmbeddingMetadata
            : reported;

    public TaskPostProcessKind ResolveFinalPostProcessKind(TaskPostProcessKind? current) =>
        _isPreciseClip ? TaskPostProcessKind.ClippingPrecise
        : current ?? TaskPostProcessKind.MovingFiles;

    private bool CheckPrimaryMediaCompleted()
    {
        if (_primaryMediaCompleted)
        {
            return true;
        }

        if (!HasPrimaryMedia)
        {
            return true;
        }

        if (_hasVideo && _videoHasBundledAudio)
        {
            if (_videoFinished)
            {
                _primaryMediaCompleted = true;
            }

            return _primaryMediaCompleted;
        }

        bool videoReady = !_hasVideo || _videoFinished;
        int requiredAudio = _hasAudio ? Math.Max(_planAudioIds.Count, 1) : 0;
        bool audioReady = !_hasAudio || _finishedAudioKeys.Count >= requiredAudio;
        if (videoReady && audioReady)
        {
            _primaryMediaCompleted = true;
        }

        return _primaryMediaCompleted;
    }

    private static bool IsPostDownloadExclusivePostProcessor(TaskPostProcessKind? ppKind) =>
        ppKind is TaskPostProcessKind.Merging
            or TaskPostProcessKind.ExtractingAudio
            or TaskPostProcessKind.EmbeddingSubtitles
            or TaskPostProcessKind.EmbeddingThumbnail
            or TaskPostProcessKind.EmbeddingMetadata
            or TaskPostProcessKind.ClippingPrecise
            or TaskPostProcessKind.MovingFiles;

    private static double ComputeVideoCeiling(
        VideoStreamFact? selectedVideo,
        CanonicalMedia? media,
        IReadOnlyList<string> planAudioIds,
        bool hasSplitAudio,
        double postProcessCeiling)
    {
        if (!hasSplitAudio || media is null || planAudioIds.Count == 0)
        {
            return 0.80;
        }

        long totalAudioBytes = 0;
        bool allAudioKnown = true;
        foreach (string id in planAudioIds)
        {
            AudioStreamFact? aud = media.AudioStreams
                .FirstOrDefault(a => string.Equals(a.FormatId, id, StringComparison.OrdinalIgnoreCase));
            if (aud?.SizeBytes is not > 0)
            {
                allAudioKnown = false;
                continue;
            }

            totalAudioBytes += aud.SizeBytes.Value;
        }

        if (!allAudioKnown || selectedVideo?.SizeBytes is not > 0)
        {
            return 0.80;
        }

        double totalMediaBytes = selectedVideo.SizeBytes.Value + totalAudioBytes;
        if (totalMediaBytes <= 0)
        {
            return 0.80;
        }

        double weighted = (selectedVideo.SizeBytes.Value / totalMediaBytes) * postProcessCeiling;
        return Math.Clamp(weighted, 0.50, 0.945);
    }

    private TaskStreamKind? ClassifyStreamKind(DownloadProgressUpdate prog)
    {
        // 1. Check file extensions first after stripping temporary suffixes (.part / .ytdl),
        //    because yt-dlp leaks parent video vcodec/acodec into subtitle/cover progress info.
        string? ext = ExtractCleanedExtension(prog.FileName);
        if (ext is not null)
        {
            if (SubtitleExtensions.Contains(ext))
            {
                return TaskStreamKind.Subtitle;
            }

            if (CoverExtensions.Contains(ext))
            {
                return TaskStreamKind.Cover;
            }
        }

        // 2. Match explicit format ID against plan and canonical media streams.
        if (!string.IsNullOrWhiteSpace(prog.FormatId))
        {
            string fmt = prog.FormatId.Trim();
            if (_planAudioIdSet.Contains(fmt))
            {
                return TaskStreamKind.Audio;
            }

            if (!string.IsNullOrWhiteSpace(_videoFormatId)
                && string.Equals(fmt, _videoFormatId, StringComparison.OrdinalIgnoreCase))
            {
                if (_videoHasBundledAudio || (!IsNoneCodec(prog.VCodec) && !IsNoneCodec(prog.ACodec)))
                {
                    return TaskStreamKind.Muxed;
                }

                return TaskStreamKind.Video;
            }

            if (_media is not null)
            {
                if (_media.AudioStreams.Any(a => string.Equals(a.FormatId, fmt, StringComparison.OrdinalIgnoreCase)))
                {
                    return TaskStreamKind.Audio;
                }

                VideoStreamFact? matchedVideo = _media.VideoStreams
                    .FirstOrDefault(v => string.Equals(v.FormatId, fmt, StringComparison.OrdinalIgnoreCase));
                if (matchedVideo is not null)
                {
                    return matchedVideo.HasBundledAudio ? TaskStreamKind.Muxed : TaskStreamKind.Video;
                }
            }
        }

        // 3. Inspect codecs before audio extensions so Opus-in-webm / AAC-in-mp4 is classified accurately.
        bool hasV = !IsNoneCodec(prog.VCodec);
        bool hasA = !IsNoneCodec(prog.ACodec);
        if (hasV && hasA)
        {
            return TaskStreamKind.Muxed;
        }

        if (hasV)
        {
            return TaskStreamKind.Video;
        }

        if (hasA)
        {
            return TaskStreamKind.Audio;
        }

        // 4. Audio-only container extensions when codec metadata wasn't provided.
        if (ext is not null && AudioOnlyExtensions.Contains(ext))
        {
            return TaskStreamKind.Audio;
        }

        // 5. Fallback from execution plan.
        if (_deliveryMode == DeliveryMode.SubtitleOnly)
        {
            return TaskStreamKind.Subtitle;
        }

        if (_deliveryMode == DeliveryMode.CoverOnly)
        {
            return TaskStreamKind.Cover;
        }

        if (!_hasVideo && _hasAudio)
        {
            return TaskStreamKind.Audio;
        }

        if (_hasVideo)
        {
            if (_hasSplitAudio && _videoFinished)
            {
                return TaskStreamKind.Audio;
            }

            return _videoHasBundledAudio ? TaskStreamKind.Muxed : TaskStreamKind.Video;
        }

        return null;
    }

    private (int Index, int Total) TrackAudioStream(string? formatId)
    {
        if (!string.IsNullOrWhiteSpace(formatId))
        {
            string trimmed = formatId.Trim();
            int planIdx = _planAudioIds.FindIndex(id => string.Equals(id, trimmed, StringComparison.OrdinalIgnoreCase));
            if (planIdx >= 0)
            {
                return (planIdx + 1, Math.Max(_planAudioIds.Count, 1));
            }

            int seenIdx = _seenAudioIds.FindIndex(id => string.Equals(id, trimmed, StringComparison.OrdinalIgnoreCase));
            if (seenIdx < 0)
            {
                _seenAudioIds.Add(trimmed);
                seenIdx = _seenAudioIds.Count - 1;
            }

            int total = Math.Max(_planAudioIds.Count, _seenAudioIds.Count);
            return (seenIdx + 1, Math.Max(total, 1));
        }

        int fallbackTotal = Math.Max(_planAudioIds.Count, Math.Max(_seenAudioIds.Count, 1));
        return (1, fallbackTotal);
    }

    /// <summary>
    /// Adds up what every stream contributes. For streams downloaded in turn this equals "video first,
    /// audio after"; for side-by-side streams a finished small audio track no longer looks like a finished video.
    /// </summary>
    private double CombineRatio(StreamBook observed)
    {
        if (observed.Kind is TaskStreamKind.Subtitle or TaskStreamKind.Cover)
        {
            return observed.Ratio * 0.95;
        }

        List<StreamBook> audio = _books.FindAll(b => b.Kind == TaskStreamKind.Audio);
        double audioRatio = audio.Count > 0 ? audio.Average(b => b.Ratio) : 0.0;
        if (_hasSplitAudio)
        {
            double videoRatio = _books.Find(b => b.Kind is TaskStreamKind.Video or TaskStreamKind.Muxed)?.Ratio ?? 0.0;
            return videoRatio * _videoCeiling + audioRatio * Math.Max(0.01, PostProcessCeiling - _videoCeiling);
        }

        return (observed.Kind == TaskStreamKind.Audio ? audioRatio : observed.Ratio) * PostProcessCeiling;
    }

    private static string? ExtractCleanedExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string cleaned = fileName.Trim();
        while (cleaned.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
            || cleaned.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^5];
        }

        string ext = Path.GetExtension(cleaned);
        return string.IsNullOrWhiteSpace(ext) ? null : ext.ToLowerInvariant();
    }

    private static bool IsNoneCodec(string? codec) =>
        string.IsNullOrWhiteSpace(codec)
        || string.Equals(codec.Trim(), "none", StringComparison.OrdinalIgnoreCase);
}
