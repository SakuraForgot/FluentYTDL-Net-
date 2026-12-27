using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Routes;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Download;

/// <param name="Work">The task with its identity and core filled in.</param>
internal sealed record PreparedTaskPlan(QueuedDownloadWork Work, ExecutionPlan Plan, CanonicalMedia? Media, ResolvedExecutionAuth Auth);

/// <summary>
/// Decides, before a task downloads anything, which identity it uses and what exactly it downloads.
/// Reads the video first when the task has no usable plan yet.
/// </summary>
internal sealed class TaskPlanPreparer(
    AuthService auth,
    RouteRunner routes,
    PotSupervisor pot,
    ObservabilityService observability,
    TaskStateWriter state)
{
    public static AccountPlatformKind AccountPlatform(ParsedUrlTarget target) =>
        target.Platform == PlatformKind.Twitter ? AccountPlatformKind.X : AccountPlatformKind.YouTube;

    /// <returns>Null when the task cannot go on; its state is already stored.</returns>
    public async Task<PreparedTaskPlan?> PrepareAsync(
        QueuedDownloadWork work,
        ActiveTaskExecution exec,
        RouteAttempts attempts,
        AppSettings settings,
        string runId,
        CancellationToken ct)
    {
        AccountPlatformKind platform = AccountPlatform(work.Target);
        ResolvedExecutionAuth authState = await auth.ResolveExecutionAuthAsync(platform, attempts.Current.Guest, ct, work.Intent.AccountProfileId).ConfigureAwait(false);

        if (attempts.AccountRemoved)
        {
            await state.PersistAsync(exec, TaskStatusKind.AttentionNeeded, "account_removed").ConfigureAwait(false);
            return null;
        }

        CanonicalMedia? media = work.Media;
        ExecutionPlan? plan = work.Plan;

        if (platform == AccountPlatformKind.YouTube
            && authState.IsEffectiveGuest
            && (media is { ResolvedAsGuest: false } || (plan is not null && media is null)))
        {
            observability.Log(
                TraceLogLevel.Info,
                "download.auth",
                $"Task {work.InitialRecord.Id}: temporary guest mode active; discarding pre-resolved account plan and re-extracting as guest.",
                taskId: work.InitialRecord.Id,
                runId: runId);
            media = null;
            plan = null;
        }

        // Blind-preset tasks (or invalidated account plans) MUST extract facts and run ResolvePlan before downloading.
        if (plan is null || plan.RequiresFactsBeforeExecution || media is null)
        {
            await ShowExtractingAsync().ConfigureAwait(false);
            media = await routes.ExtractAsync(
                work.Target,
                attempts,
                flowId: runId,
                accountProfileId: work.Intent.AccountProfileId,
                onSwitch: ShowExtractingAsync,
                ct: ct).ConfigureAwait(false);
            authState = await auth.ResolveExecutionAuthAsync(platform, media.ResolvedAsGuest, ct, work.Intent.AccountProfileId).ConfigureAwait(false);
            plan = ResolvePlan(work, media, settings, authState);
            work = work with
            {
                Intent = work.Intent with { ForceGuestMode = media.ResolvedAsGuest, YtDlpCore = media.YtDlpCore },
                // Partial files of another route do not fit this one.
                IsResume = work.IsResume && !attempts.Switched,
            };

            lock (exec.StateLock)
            {
                exec.CurrentRecord = exec.CurrentRecord with
                {
                    Title = media.Summary.Title,
                    ChannelName = media.Summary.ChannelName,
                    DurationSeconds = media.Summary.DurationSeconds,
                    ThumbnailUrl = TaskThumbnail.Resolve(media, work.Target) ?? exec.CurrentRecord.ThumbnailUrl,
                    ExecutionPlanJson = JsonSerializer.Serialize(plan, AppJsonContext.Default.ExecutionPlan),
                    EffectiveIntentJson = JsonSerializer.Serialize(work.Intent, AppJsonContext.Default.EffectiveIntent),
                };
            }
        }

        if (!plan.IsExecutable)
        {
            string detail = plan.BlockedReasonCode ?? "plan_blocked";
            TaskStatusKind blockedStatus = detail == "quality_below_floor"
                ? TaskStatusKind.AttentionNeeded
                : TaskStatusKind.Failed;
            observability.Log(
                blockedStatus == TaskStatusKind.AttentionNeeded ? TraceLogLevel.Warning : TraceLogLevel.Error,
                "download.blocked",
                detail,
                taskId: work.InitialRecord.Id,
                runId: runId);
            await state.PersistAsync(exec, blockedStatus, detail).ConfigureAwait(false);
            return null;
        }

        return new PreparedTaskPlan(work, plan, media, authState);

        Task ShowExtractingAsync() => attempts.Switched
            ? state.PersistAsync(exec, TaskStatusKind.Extracting, "switching_route")
            : state.PersistAsync(exec, TaskStatusKind.Extracting, "resolving_facts");
    }

    public ExecutionPlan ResolvePlan(
        QueuedDownloadWork work,
        CanonicalMedia media,
        AppSettings settings,
        ResolvedExecutionAuth authState)
    {
        bool potReady = work.Target.Platform != PlatformKind.Youtube
            || (settings.PotEnabled && pot.IsReadyAndUsable);
        RuntimeCapabilities caps = new(
            PotEnabled: settings.PotEnabled,
            IsAnonymousMode: AccountPlatform(work.Target) == AccountPlatformKind.YouTube && authState.IsEffectiveGuest,
            AccountSabrRestricted: authState.EffectiveSabrOnly,
            HasAccountCredential: authState.SavedProfile is not null,
            ConcurrentFragments: settings.ConcurrentFragments,
            Retries: settings.RetryBudget,
            PotReady: potReady);
        return PlanResolver.ResolvePlan(media, work.Intent, caps, auth.Sabr.Policy);
    }
}
