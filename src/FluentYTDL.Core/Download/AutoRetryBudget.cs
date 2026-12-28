using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Core.Routes;

namespace FluentYTDL.Core.Download;

/// <summary>
/// Decides whether a failed task tries again by itself and how long it waits first. Which problems are worth it, and
/// how often, is stated per problem in error_rules.json.
/// </summary>
/// <param name="limit">The user's retry setting; 0 turns it off.</param>
internal sealed class AutoRetryBudget(int limit)
{
    /// <summary>For one run of a task, whatever the problems were.</summary>
    public const int HardLimit = 5;

    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(2);
    private readonly Dictionary<string, int> _used = [];

    /// <returns>How long to wait before the next try, or null when the task has to give up.</returns>
    public TimeSpan? Next(DiagnosisResult diagnosis)
    {
        RetryPolicyInfo rule = diagnosis.Retry;
        int used = _used.GetValueOrDefault(diagnosis.Code);
        if (rule.Policy is not (RetryPolicyKind.Immediate or RetryPolicyKind.Backoff)
            || used >= rule.MaxAttempts
            || _used.Values.Sum() >= Math.Min(limit, HardLimit)
            // The download pause handles this one: it needs the user.
            || DownloadRoutePolicy.StopsAllRoutes(diagnosis.Code))
        {
            return null;
        }

        _used[diagnosis.Code] = used + 1;
        TimeSpan wait = rule.Policy == RetryPolicyKind.Immediate ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(rule.BaseSeconds * Math.Pow(2, used));
        return wait < LongestWait ? wait : LongestWait;
    }
}
