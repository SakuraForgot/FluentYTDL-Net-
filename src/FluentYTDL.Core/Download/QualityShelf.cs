using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Storage;

namespace FluentYTDL.Core.Download;

/// <summary>
/// Keeps track of tasks that wait because YouTube holds back a better picture: pauses the queue when that happens
/// to several videos in a row, counts them for one summary at the end, and queues them again once something changed.
/// </summary>
/// <param name="retry">Queues a task again, by its id.</param>
internal sealed class QualityShelf(
    SqliteDatabase db,
    NetworkGatekeeper gatekeeper,
    ObservabilityService observability,
    Func<string, CancellationToken, Task> retry)
{
    /// <summary>After this many in a row it is not about single videos any more.</summary>
    public const int PauseAfter = 3;

    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _retrying = new(1, 1);
    private int _inARow;
    private int _sinceSummary;

    /// <param name="othersWaiting">Whether there is anything a pause could hold back.</param>
    public void Add(bool othersWaiting)
    {
        lock (_lock)
        {
            _sinceSummary++;
            if (++_inARow < PauseAfter || !othersWaiting)
            {
                return;
            }

            _inARow = 0;
        }

        gatekeeper.TripRateLimitPause(ContractCodeCatalog.QualityRestricted);
    }

    /// <summary>A task got the picture it asked for, so nothing is wrong in general.</summary>
    public void NoteGoodQuality()
    {
        lock (_lock)
        {
            _inARow = 0;
        }
    }

    /// <summary>How many tasks were put aside since the last call.</summary>
    public int TakeCount()
    {
        lock (_lock)
        {
            (int count, _sinceSummary, _inARow) = (_sinceSummary, 0, 0);
            return count;
        }
    }

    /// <summary>Queues every waiting task again, the oldest first.</summary>
    public async Task RetryAllAsync(string reason, CancellationToken ct)
    {
        try
        {
            await _retrying.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                List<string> waiting = await FindAsync(ct).ConfigureAwait(false);
                if (gatekeeper.PausedByQuality)
                {
                    gatekeeper.Resume();
                }

                if (waiting.Count == 0)
                {
                    return;
                }

                observability.Log(TraceLogLevel.Info, "download.quality", $"Queueing {waiting.Count} task(s) with a restricted picture again: {reason}.");
                foreach (string id in Enumerable.Reverse(waiting))
                {
                    await retry(id, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                _retrying.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            observability.Log(TraceLogLevel.Warning, "download.quality", $"Could not queue the waiting tasks again: {ex.Message}");
        }
    }

    private async Task<List<string>> FindAsync(CancellationToken ct)
    {
        List<string> ids = [];
        TaskPageResult? page = null;
        do
        {
            page = await db.QueryTasksPageAsync(
                limit: 500,
                cursorUpdatedAtMs: page?.NextCursorUpdatedAtMs,
                cursorId: page?.NextCursorId,
                statusFilter: TaskStatusKind.AttentionNeeded,
                ct: ct).ConfigureAwait(false);
            ids.AddRange(page.Items.Where(t => t.StatusDetailCode == ContractCodeCatalog.QualityRestricted).Select(t => t.Id));
        }
        while (page.HasMore);
        return ids;
    }
}
