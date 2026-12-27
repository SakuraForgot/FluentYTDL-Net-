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
    TaskStateWriter state,
    QualityShelf shelf,
    Func<bool> othersWaiting)
{
    private readonly BetterQualitySearch _betterQuality = new(routes);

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
                bypassCache: work.ReadAgain,
                flowId: runId,
                accountProfileId: work.Intent.AccountProfileId,
                onSwitch: ShowExtractingAsync,
                ct: ct).ConfigureAwait(false);
            plan = await PlanForAsync(media).ConfigureAwait(false);
            await UseAsync(media, plan).ConfigureAwait(false);
        }

        // A half-finished download was accepted with this quality before.
        bool isHalfDone = work.IsResume && work.InitialRecord.ProgressRatio > 0;
        if (plan.QualityCheck.Restriction is not null && !isHalfDone)
        {
            (CanonicalMedia best, plan) = await _betterQuality.RunAsync(
                work.Target, work.Intent.AccountProfileId, media, plan, attempts, work.ReadAgain, PlanForAsync, ShowExtractingAsync, runId, ct).ConfigureAwait(false);
            if (!ReferenceEquals(best, media))
            {
                media = best;
                await UseAsync(media, plan).ConfigureAwait(false);
            }

            if (plan.QualityCheck.Restriction is { } restriction
                && !work.Intent.AcceptRestrictedQuality
                && settings.RestrictedQuality == RestrictedQualityAction.Shelve)
            {
                observability.Log(
                    TraceLogLevel.Warning,
                    "download.quality",
                    $"Put aside: only {plan.QualityCheck.MaxAvailableNominalTier}p can be downloaded ({restriction}).",
                    taskId: work.InitialRecord.Id,
                    runId: runId);
                await state.PersistAsync(exec, TaskStatusKind.AttentionNeeded, ContractCodeCatalog.QualityRestricted).ConfigureAwait(false);
                shelf.Add(othersWaiting());
                return null;
            }
        }

        if (plan.QualityCheck.Restriction is null && media.Summary.Platform == PlatformKind.Youtube)
        {
            shelf.NoteGoodQuality();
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

        async Task<ExecutionPlan> PlanForAsync(CanonicalMedia read) => ResolvePlan(
            work,
            read,
            settings,
            await auth.ResolveExecutionAuthAsync(platform, read.ResolvedAsGuest, ct, work.Intent.AccountProfileId).ConfigureAwait(false));

        async Task UseAsync(CanonicalMedia read, ExecutionPlan chosen)
        {
            authState = await auth.ResolveExecutionAuthAsync(platform, read.ResolvedAsGuest, ct, work.Intent.AccountProfileId).ConfigureAwait(false);
            work = work with
            {
                Intent = work.Intent with { ForceGuestMode = read.ResolvedAsGuest, YtDlpCore = read.YtDlpCore },
                // Partial files of another route do not fit this one.
                IsResume = work.IsResume && !attempts.Switched,
            };

            lock (exec.StateLock)
            {
                exec.CurrentRecord = exec.CurrentRecord with
                {
                    Title = read.Summary.Title,
                    ChannelName = read.Summary.ChannelName,
                    DurationSeconds = read.Summary.DurationSeconds,
                    ThumbnailUrl = TaskThumbnail.Resolve(read, work.Target) ?? exec.CurrentRecord.ThumbnailUrl,
                    ExecutionPlanJson = JsonSerializer.Serialize(chosen, AppJsonContext.Default.ExecutionPlan),
                    EffectiveIntentJson = JsonSerializer.Serialize(work.Intent, AppJsonContext.Default.EffectiveIntent),
                };
            }
        }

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
