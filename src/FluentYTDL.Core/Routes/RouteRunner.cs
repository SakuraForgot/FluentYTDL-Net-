using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Settings;

namespace FluentYTDL.Core.Routes;

/// <summary>
/// Works out which routes a video may take right now, and reads videos and lists along them until one works.
/// The rules themselves are in <see cref="DownloadRoutePolicy"/>.
/// </summary>
public sealed class RouteRunner(
    SettingsService settings,
    AuthService auth,
    ExtractionCoordinator extractor,
    ObservabilityService observability,
    RouteMemory? memory = null)
{
    private readonly RouteMemory _memory = memory ?? new RouteMemory();

    /// <summary>A changed core can turn any earlier result around.</summary>
    public void ForgetWhatWorked() => _memory.Forget();

    /// <summary>The routes for a task, starting with the one it already used.</summary>
    public Task<RouteAttempts> PlanTaskAsync(ParsedUrlTarget target, EffectiveIntent intent, CancellationToken ct) =>
        PlanAsync(target, intent.Route ?? DownloadRoutePolicy.FromSettings(settings.GetSnapshot()), intent, ct);

    /// <summary>The routes for something the user opens now, by the current settings.</summary>
    public Task<RouteAttempts> PlanAsync(ParsedUrlTarget target, CancellationToken ct) =>
        PlanAsync(target, DownloadRoutePolicy.FromSettings(settings.GetSnapshot()), intent: null, ct);

    public async Task<CanonicalMedia> ExtractAsync(
        ParsedUrlTarget target,
        RouteAttempts attempts,
        bool bypassCache = false,
        string? flowId = null,
        string? accountProfileId = null,
        Func<Task>? onSwitch = null,
        CancellationToken ct = default)
    {
        while (true)
        {
            RouteStep step = attempts.Current;
            try
            {
                CanonicalMedia media = await extractor.ExtractSingleAsync(
                    target, bypassCache, flowId, step.Guest, ct, accountProfileId, step.Core).ConfigureAwait(false);
                if (attempts.LastFailure?.Phase == "parse")
                {
                    await RememberAsync(target, attempts, accountProfileId, ct).ConfigureAwait(false);
                }

                return media;
            }
            catch (ExtractionException ex)
            {
                if (!attempts.MoveOn(ex.Diagnosis))
                {
                    throw new ExtractionException(attempts.Explain(), ex.Message);
                }

                LogSwitch(attempts, flowId);
                if (onSwitch is not null)
                {
                    await onSwitch().ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>Reads a list. Another route is only tried when the first one gave no entry at all.</summary>
    public async Task<int> StreamListAsync(
        ParsedUrlTarget target,
        Func<MediaSummary, Task> onEntry,
        string? flowId = null,
        Action<string?, string?>? onPlaylistMeta = null,
        bool bypassCache = false,
        int? maxEntries = null,
        CancellationToken ct = default)
    {
        TaskRoutePlan route = DownloadRoutePolicy.ForList(target, DownloadRoutePolicy.FromSettings(settings.GetSnapshot()));
        RouteAttempts attempts = await PlanAsync(target, route, intent: null, ct).ConfigureAwait(false);
        while (true)
        {
            RouteStep step = attempts.Current;
            try
            {
                int count = await extractor.StreamPlaylistAsync(
                    target, onEntry, flowId, ct, onPlaylistMeta, bypassCache, maxEntries, step.Guest, step.Core).ConfigureAwait(false);
                if (attempts.Switched)
                {
                    await RememberAsync(target, attempts, accountProfileId: null, ct).ConfigureAwait(false);
                }

                return count;
            }
            catch (ExtractionException ex)
            {
                if (!attempts.MoveOn(ex.Diagnosis))
                {
                    throw new ExtractionException(attempts.Explain(), ex.Message);
                }

                LogSwitch(attempts, flowId);
            }
        }
    }

    /// <summary>Lets the next videos start with the route that just worked, if the one before failed for a reason they share.</summary>
    public async Task RememberAsync(ParsedUrlTarget target, RouteAttempts attempts, string? accountProfileId, CancellationToken ct)
    {
        if (target.Platform == PlatformKind.Youtube
            && attempts is { Switched: true, LastFailure: { } failure }
            && DownloadRoutePolicy.ConcernsOtherVideosToo(failure.Code))
        {
            ResolvedExecutionAuth account = await AccountAsync(target, accountProfileId, ct).ConfigureAwait(false);
            _memory.Remember(attempts.Current, Circumstances(account));
        }
    }

    public void LogSwitch(RouteAttempts attempts, string? flowId)
    {
        RouteStep now = attempts.Current;
        observability.Log(
            TraceLogLevel.Info,
            "route.switch",
            $"Route failed with '{attempts.LastFailure?.Code}'; starting over as {(now.Guest ? "visitor" : "account")} with core '{now.Core.Core}'.",
            flowId: flowId);
    }

    private async Task<RouteAttempts> PlanAsync(ParsedUrlTarget target, TaskRoutePlan route, EffectiveIntent? intent, CancellationToken ct)
    {
        ResolvedExecutionAuth account = await AccountAsync(target, intent?.AccountProfileId, ct).ConfigureAwait(false);
        bool hasAccount = !account.IsEffectiveGuest;
        if (target.Platform != PlatformKind.Youtube)
        {
            // X has no visitor mode of its own: the account is used when there is one.
            return new RouteAttempts([new RouteStep(!hasAccount, DownloadRoutePolicy.ChooseCore(route, !hasAccount))], account.BoundAccountMissing);
        }

        RouteStep? used = null;
        if (intent?.ForceGuestMode is { } usedGuest && (usedGuest || hasAccount))
        {
            used = new RouteStep(usedGuest, DownloadRoutePolicy.ChooseCore(intent, settings.GetSnapshot(), usedGuest));
        }

        // A visitor task without an account was created while accounts were switched off, and stays without one.
        bool mayUseAccount = hasAccount && !(intent is { ForceGuestMode: true, AccountProfileId: null });
        IReadOnlyList<RouteStep> steps = DownloadRoutePolicy.Order(
            route,
            mayUseAccount,
            auth.Sabr.Policy.Enabled,
            used,
            used is null ? _memory.Recall(Circumstances(account)) : null);
        bool needsAccount = intent?.ForceGuestMode == false
            || (intent?.ForceGuestMode is null && route is { First: RouteIdentityKind.Account, SwitchOnFailure: false });
        return new RouteAttempts(steps, account.BoundAccountMissing && needsAccount);
    }

    private Task<ResolvedExecutionAuth> AccountAsync(ParsedUrlTarget target, string? accountProfileId, CancellationToken ct) =>
        auth.ResolveExecutionAuthAsync(
            target.Platform == PlatformKind.Twitter ? AccountPlatformKind.X : AccountPlatformKind.YouTube,
            forceGuestMode: null,
            ct,
            accountProfileId);

    private string Circumstances(ResolvedExecutionAuth account)
    {
        AppSettings now = settings.GetSnapshot();
        return $"{account.CacheIdentityKey}|{now.ProxyMode}:{now.ProxyAddress}|{now.PotEnabled}|{now.GuestCore}:{now.AccountCore}:{now.FirstRoute}";
    }
}
