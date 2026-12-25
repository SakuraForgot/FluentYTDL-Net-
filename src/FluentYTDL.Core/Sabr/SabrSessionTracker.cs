using FluentYTDL.Contracts.Tasks;

namespace FluentYTDL.Core.Sabr;

/// <summary>
/// Owns runtime SABR fallback state for anonymous/guest sessions and computes effective
/// SABR fallback flags from the active <see cref="YouTubeSabrPolicy"/>.
/// </summary>
public sealed class SabrSessionTracker
{
    private volatile bool _guestSessionSabrOnly;

    public SabrSessionTracker(YouTubeSabrPolicy? policy = null)
    {
        Policy = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
    }

    public YouTubeSabrPolicy Policy { get; }

    public bool GuestSessionSabrOnly => Policy.Enabled && _guestSessionSabrOnly;

    public void SetGuestSessionSabrOnly(bool value)
    {
        _guestSessionSabrOnly = Policy.Enabled && value;
    }

    public void ResetGuestSessionSabrOnly()
    {
        _guestSessionSabrOnly = false;
    }

    public bool ResolveEffectiveSabrOnly(
        bool isEffectiveGuest,
        AccountPlatformKind platform,
        AccountProfileRecord? activeProfile)
    {
        if (!Policy.Enabled)
        {
            return false;
        }

        if (isEffectiveGuest)
        {
            return platform == AccountPlatformKind.YouTube && _guestSessionSabrOnly;
        }

        return activeProfile?.SabrOnly ?? false;
    }
}
