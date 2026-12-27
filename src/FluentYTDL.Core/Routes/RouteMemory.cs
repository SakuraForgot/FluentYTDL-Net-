namespace FluentYTDL.Core.Routes;

/// <summary>
/// Remembers the route that worked after another one failed, so the next videos do not run into the same wall first.
/// Only kept in memory, only for a while, and only as long as the circumstances (account, network, settings) are the same.
/// </summary>
public sealed class RouteMemory(TimeProvider? clock = null)
{
    /// <summary>After this the preferred route gets another chance: YouTube's blocks come and go.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromHours(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private (RouteStep Step, string Circumstances, DateTimeOffset Since)? _worked;

    public void Remember(RouteStep step, string circumstances)
    {
        lock (_lock)
        {
            _worked = (step, circumstances, _clock.GetUtcNow());
        }
    }

    public RouteStep? Recall(string circumstances)
    {
        lock (_lock)
        {
            return _worked is { } w && w.Circumstances == circumstances && _clock.GetUtcNow() - w.Since < KeptFor ? w.Step : null;
        }
    }

    public void Forget()
    {
        lock (_lock)
        {
            _worked = null;
        }
    }
}
