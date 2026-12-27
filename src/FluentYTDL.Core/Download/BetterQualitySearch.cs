using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Routes;

namespace FluentYTDL.Core.Download;

/// <summary>
/// Looks for a better picture on the routes a task has not tried yet, after YouTube held one back.
/// Never makes things worse: when no route does better, the task keeps what it had.
/// </summary>
internal sealed class BetterQualitySearch(RouteRunner routes)
{
    /// <param name="planFor">Plans the task again with what another route read.</param>
    /// <returns>The best that was found. <paramref name="attempts"/> stands on its route.</returns>
    public async Task<(CanonicalMedia Media, ExecutionPlan Plan)> RunAsync(
        ParsedUrlTarget target,
        string? accountProfileId,
        CanonicalMedia media,
        ExecutionPlan plan,
        RouteAttempts attempts,
        bool bypassCache,
        Func<CanonicalMedia, Task<ExecutionPlan>> planFor,
        Func<Task> onSwitch,
        string runId,
        CancellationToken ct)
    {
        (CanonicalMedia Media, ExecutionPlan Plan, RouteStep Step) best = (media, plan, attempts.Current);
        QualityRestrictionKind? restriction = plan.QualityCheck.Restriction;
        while (restriction is { } cause && attempts.MoveOn(AsFailure(cause)))
        {
            routes.LogSwitch(attempts, runId);
            await onSwitch().ConfigureAwait(false);
            CanonicalMedia found;
            try
            {
                found = await routes.ExtractAsync(target, attempts, bypassCache, runId, accountProfileId, onSwitch, ct).ConfigureAwait(false);
            }
            catch (ExtractionException)
            {
                break;
            }

            ExecutionPlan foundPlan = await planFor(found).ConfigureAwait(false);
            restriction = foundPlan.QualityCheck.Restriction;
            if (IsBetter(foundPlan.QualityCheck, best.Plan.QualityCheck))
            {
                best = (found, foundPlan, attempts.Current);
            }
        }

        attempts.SettleOn(best.Step);
        return (best.Media, best.Plan);
    }

    private static bool IsBetter(QualityCheckResult found, QualityCheckResult best)
    {
        int gain = (found.MaxAvailableNominalTier ?? 0) - (best.MaxAvailableNominalTier ?? 0);

        // The same picture without a SABR warning: the video has no better one. Missing formats were really there, though.
        return gain > 0 || (gain == 0 && found.Restriction is null && best.Restriction == QualityRestrictionKind.SabrForced);
    }

    /// <summary>The routes already know which of them help against these two problems.</summary>
    private static DiagnosisResult AsFailure(QualityRestrictionKind cause) => new(
        Code: cause == QualityRestrictionKind.MissingPot ? "pot_token_required" : "sabr_formats_skipped",
        Category: "quality",
        Severity: DiagnosticSeverityKind.Recoverable,
        Component: "planner",
        FixActionCode: null,
        Retry: new RetryPolicyInfo(RetryPolicyKind.AfterFix, 0, 0),
        ExitCode: 0,
        Phase: "plan",
        RulesVersion: 0,
        OverrideTitle: null,
        OverrideMessage: null,
        ExtraNoteCodes: [],
        Events: [],
        RawTail: string.Empty);
}
