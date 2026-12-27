using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Settings;

namespace FluentYTDL.Core.Routes;

/// <summary>Writes into a new task which route settings, account, identity and core it goes with.</summary>
public sealed class TaskRouteBinder(SettingsService settings, AuthService auth, ExtractionCoordinator extractor)
{
    /// <returns>The media is dropped when it was read with an account that must not be used any more.</returns>
    public async Task<(EffectiveIntent Intent, CanonicalMedia? Media)> BindAsync(
        PlatformKind platform,
        EffectiveIntent intent,
        CanonicalMedia? media,
        CancellationToken ct)
    {
        AccountPlatformKind accounts = platform == PlatformKind.Twitter ? AccountPlatformKind.X : AccountPlatformKind.YouTube;
        ResolvedExecutionAuth now = await auth.ResolveExecutionAuthAsync(accounts, null, ct).ConfigureAwait(false);
        bool? guest = null;
        if (platform == PlatformKind.Youtube && media is not null)
        {
            guest = extractor.ResolveAuthoritativeGuestFlag(media);
            if (guest == false && now.IsEffectiveGuest)
            {
                media = null;
                guest = null;
            }
        }

        return (
            intent with
            {
                Route = DownloadRoutePolicy.FromSettings(settings.GetSnapshot()),
                YtDlpCore = media?.YtDlpCore,
                // Accounts are switched off right now: this task never uses one, also after they are switched on again.
                ForceGuestMode = now.IsTemporaryGuestMode ? true : guest,
                AccountProfileId = now.IsTemporaryGuestMode
                    ? null
                    : await auth.ResolveBindingAsync(accounts, media?.AccountScopeKey, ct).ConfigureAwait(false),
            },
            media);
    }
}
