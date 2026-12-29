namespace FluentYTDL.Core.AppUpdate;

/// <summary>Where releases of the program are looked up.</summary>
/// <param name="IsLocal">A rehearsal on this computer; only then may files come from it.</param>
internal sealed record AppUpdateSource(string ReleasesUrl, bool IsLocal)
{
    /// <summary>Set to a <c>http://127.0.0.1:port/…</c> list of releases to try an update before it is published.</summary>
    public const string RehearsalVariable = "FLUENTYTDL_UPDATE_REHEARSAL_URL";

    public static AppUpdateSource GitHub { get; } =
        new("https://api.github.com/repos/SakuraForgot/FluentYTDL-Net-/releases?per_page=30", IsLocal: false);

    /// <summary>Anything but this computer is ignored, so the variable cannot send users elsewhere.</summary>
    public static AppUpdateSource Choose(string? rehearsalUrl) =>
        Uri.TryCreate(rehearsalUrl, UriKind.Absolute, out Uri? uri) && uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp
            ? new AppUpdateSource(uri.AbsoluteUri, IsLocal: true)
            : GitHub;
}
