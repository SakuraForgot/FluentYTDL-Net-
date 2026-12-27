using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Core.Settings;

namespace FluentYTDL.Core.Extraction;

public sealed record GatekeeperStatus(bool PausedByRateLimit, string? ReasonCode, DateTimeOffset? TrippedAtUtc);

/// <summary>
/// Coordinates extraction concurrency slots and acts as a shared C+E valve that halts new
/// dispatches when YouTube/X returns HTTP 429, or several videos in a row come with a restricted picture,
/// until the user explicitly resumes or dismisses.
/// </summary>
public sealed class NetworkGatekeeper : IDisposable
{
    private readonly SettingsService _settings;
    private readonly Lock _stateLock = new();
    private readonly SemaphoreSlim _extractionSlots;
    private TaskCompletionSource _resumeSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private GatekeeperStatus _status = new(false, null, null);

    public NetworkGatekeeper(SettingsService settings)
    {
        _settings = settings;
        _resumeSignal.TrySetResult();
        _extractionSlots = new SemaphoreSlim(Math.Clamp(_settings.GetSnapshot().MaxConcurrentExtractions, 1, 8), 8);
    }

    public event Action<GatekeeperStatus>? StatusChanged;

    public GatekeeperStatus CurrentStatus
    {
        get
        {
            lock (_stateLock)
            {
                return _status;
            }
        }
    }

    public void TripRateLimitPause(string reasonCode = "rate_limited_429")
    {
        GatekeeperStatus snapshot;
        lock (_stateLock)
        {
            if (_status.PausedByRateLimit)
            {
                if (!PausedByQuality || reasonCode == _status.ReasonCode)
                {
                    return;
                }
            }
            else
            {
                _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _status = new GatekeeperStatus(true, reasonCode, DateTimeOffset.UtcNow);
            snapshot = _status;
        }

        StatusChanged?.Invoke(snapshot);
    }

    public void Resume()
    {
        GatekeeperStatus snapshot;
        lock (_stateLock)
        {
            if (!_status.PausedByRateLimit)
            {
                return;
            }

            _status = new GatekeeperStatus(false, null, null);
            _resumeSignal.TrySetResult();
            snapshot = _status;
        }

        StatusChanged?.Invoke(snapshot);
    }

    public async Task WaitIfPausedAsync(CancellationToken ct = default)
    {
        Task waitTask;
        lock (_stateLock)
        {
            if (!_status.PausedByRateLimit)
            {
                return;
            }

            waitTask = _resumeSignal.Task;
        }

        await waitTask.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>A pause for the picture quality only holds back downloads: reading videos may be how the user finds out more.</summary>
    public bool PausedByQuality => CurrentStatus is { PausedByRateLimit: true, ReasonCode: ContractCodeCatalog.QualityRestricted };

    public async Task<IDisposable> AcquireExtractionSlotAsync(CancellationToken ct = default)
    {
        if (!PausedByQuality)
        {
            await WaitIfPausedAsync(ct).ConfigureAwait(false);
        }

        await _extractionSlots.WaitAsync(ct).ConfigureAwait(false);
        return new SlotLease(_extractionSlots);
    }

    public void Dispose()
    {
        _resumeSignal.TrySetCanceled();
        _extractionSlots.Dispose();
    }

    private sealed class SlotLease(SemaphoreSlim sem) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                sem.Release();
            }
        }
    }
}
