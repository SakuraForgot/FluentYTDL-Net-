using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Routes;

/// <summary>
/// Decides which route a video takes. A route is an identity (visitor or account) plus the yt-dlp core used with it.
/// No disk or network access.
/// </summary>
public static class DownloadRoutePolicy
{
    /// <summary>
    /// The core of a route the user left on automatic. The official build follows YouTube's changes fastest.
    /// Not yet backed by a comparison of real videos; change it here once there is one.
    /// </summary>
    public const YtDlpChannelKind AutomaticCore = YtDlpChannelKind.Stable;

    /// <summary>The route settings as they are now, for a task to keep.</summary>
    public static TaskRoutePlan FromSettings(AppSettings settings) => new(
        settings.GuestCore,
        settings.AccountCore,
        settings.FirstRoute,
        settings.SwitchRouteOnFailure);

    public static YtDlpCoreChoice ChooseCore(TaskRoutePlan route, bool guest)
    {
        YtDlpChannelKind? chosen = guest ? route.GuestCore : route.AccountCore;
        return new YtDlpCoreChoice(chosen ?? AutomaticCore, Fixed: chosen is not null);
    }

    /// <summary>The core for a task: the one it already used, as long as it still runs with the same identity.</summary>
    public static YtDlpCoreChoice ChooseCore(EffectiveIntent intent, AppSettings settings, bool guest) =>
        intent.YtDlpCore is { } used && (intent.ForceGuestMode ?? guest) == guest
            ? new YtDlpCoreChoice(used, Fixed: true)
            : ChooseCore(intent.Route ?? FromSettings(settings), guest);

    /// <summary>
    /// The routes to try, in order: the chosen identity, then the other one if allowed, then the account with the
    /// SABR core. The last one only on automatic, and only after YouTube limited the account to SABR streams.
    /// Not yet backed by a comparison of real videos; change the order here once there is one.
    /// </summary>
    /// <param name="used">The route a started task already took. It stays the first.</param>
    /// <param name="worked">The route that worked for the last video. Moves to the front when it is one of these.</param>
    public static IReadOnlyList<RouteStep> Order(
        TaskRoutePlan route,
        bool hasAccount,
        bool sabrCoreEnabled,
        RouteStep? used = null,
        RouteStep? worked = null)
    {
        bool guestFirst = route.First == RouteIdentityKind.Guest || !hasAccount;
        List<RouteStep> steps = [new(guestFirst, ChooseCore(route, guestFirst))];
        if (route.SwitchOnFailure && hasAccount)
        {
            steps.Add(new RouteStep(!guestFirst, ChooseCore(route, !guestFirst)));
        }

        if (sabrCoreEnabled && route.AccountCore is null && steps.Exists(s => !s.Guest))
        {
            steps.Add(new RouteStep(Guest: false, new YtDlpCoreChoice(YtDlpChannelKind.Sabr, Fixed: true), NeedsSabrHint: true));
        }

        if (used is not null)
        {
            steps.RemoveAll(s => s.Guest == used.Guest && (!s.NeedsSabrHint || s.Core.Core == used.Core.Core));
            steps.Insert(0, used);
        }
        else if (worked is not null && steps.Remove(worked))
        {
            steps.Insert(0, worked);
        }

        return steps;
    }

    /// <summary>The account's own lists are only complete, or only exist, when read with the account.</summary>
    public static TaskRoutePlan ForList(ParsedUrlTarget list, TaskRoutePlan route) =>
        route.SwitchOnFailure && IsPersonalList(list.ListId) ? route with { First = RouteIdentityKind.Account } : route;

    /// <summary>YouTube asked to slow down. Trying again with another identity would make it worse.</summary>
    public static bool StopsAllRoutes(string code) => code == "rate_limited_429";

    public static bool IsSabrHint(string code) => code == "sabr_formats_skipped";

    /// <summary>
    /// Whether the other identity can do better. Not for problems of the video or the network, which stay the same,
    /// and not from the account to a visitor for videos that need an account.
    /// </summary>
    public static bool OtherIdentityMayHelp(string code, bool fromGuest) => code
        is "bot_check_sign_in"
        or "http_403_forbidden"
        or "pot_token_required"
        or "pot_provider_unavailable"
        or "sabr_formats_skipped"
        or "format_unavailable"
        or "no_formats_found"
        || (fromGuest
            ? NeedsAccount(code)
            : code is "cookie_expired" or "cookie_file_invalid");

    public static bool OtherCoreMayHelp(string code) => code
        is "sabr_formats_skipped"
        or "format_unavailable"
        or "no_formats_found"
        or "extractor_broken"
        or YtDlpCores.UnavailableCode;

    /// <summary>Whether the next videos would fail the same way, unlike with a private or removed video.</summary>
    public static bool ConcernsOtherVideosToo(string code) => code
        is "bot_check_sign_in"
        or "http_403_forbidden"
        or "pot_token_required"
        or "pot_provider_unavailable"
        or "sabr_formats_skipped"
        or "cookie_expired"
        or "cookie_file_invalid";

    private static bool NeedsAccount(string code) => code
        is "login_required"
        or "age_restricted"
        or "members_only"
        or "private_video"
        or "playlist_unavailable";

    private static bool IsPersonalList(string? listId) =>
        listId is "WL" or "LL" or "LM"
        || listId?.StartsWith("RDMM", StringComparison.Ordinal) == true
        || listId?.StartsWith("RDAMVM", StringComparison.Ordinal) == true;
}
