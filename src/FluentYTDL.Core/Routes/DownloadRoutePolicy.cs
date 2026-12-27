using FluentYTDL.Contracts.Planning;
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
    public static TaskRoutePlan FromSettings(AppSettings settings) => new(settings.GuestCore, settings.AccountCore);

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
}
