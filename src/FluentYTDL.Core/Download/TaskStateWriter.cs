using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Storage;

namespace FluentYTDL.Core.Download;

/// <summary>Stores a task's state and tells the interface about it.</summary>
internal sealed class TaskStateWriter(SqliteDatabase db, Action<TaskRecord> notify)
{
    public Task PersistAsync(
        ActiveTaskExecution exec,
        TaskStatusKind status,
        string? detailCode,
        bool forcePersist = false)
    {
        TaskRecord snapshot;
        lock (exec.StateLock)
        {
            if (exec.SuppressPersistence)
            {
                return Task.CompletedTask;
            }

            if (!forcePersist
                && (exec.IsSuspended || exec.UserRequestedPause || exec.IsCancelledByUser)
                && status is TaskStatusKind.Queued or TaskStatusKind.Extracting or TaskStatusKind.Downloading or TaskStatusKind.PostProcessing)
            {
                return Task.CompletedTask;
            }

            bool isDownloading = status == TaskStatusKind.Downloading;
            bool isPostProcessing = status == TaskStatusKind.PostProcessing;
            snapshot = exec.CurrentRecord with
            {
                Status = status,
                StatusDetailCode = detailCode,
                SpeedBytesPerSec = isDownloading ? exec.CurrentRecord.SpeedBytesPerSec : null,
                EtaSeconds = isDownloading ? exec.CurrentRecord.EtaSeconds : null,
                ActiveStreamKind = isDownloading ? exec.CurrentRecord.ActiveStreamKind : null,
                ActiveStreamIndex = isDownloading ? exec.CurrentRecord.ActiveStreamIndex : null,
                ActiveStreamTotal = isDownloading ? exec.CurrentRecord.ActiveStreamTotal : null,
                ActivePostProcessKind = isPostProcessing ? exec.CurrentRecord.ActivePostProcessKind : null,
                UpdatedAtMs = NowMs(),
            };
            exec.CurrentRecord = snapshot;
        }

        return PersistAsync(snapshot);
    }

    public async Task PersistAsync(TaskRecord record, CancellationToken ct = default)
    {
        await db.UpsertTaskAsync(record, ct).ConfigureAwait(false);
        Notify(record);
    }

    public void Notify(TaskRecord record) => notify(record);

    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
