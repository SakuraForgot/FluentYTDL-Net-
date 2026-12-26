using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Runtime;
using Microsoft.Web.WebView2.Core;

namespace FluentYTDL.Host;

/// <summary>
/// Renews an account by visiting the site in its own browser profile, muted and without a window.
/// The page itself rotates the session cookies, as it does in a normal browser.
/// </summary>
internal sealed class BrowserAccountRenewer(
    AppPaths paths,
    Func<AppSettings> settings,
    Func<Func<Task<RenewalCapture>>, Task<RenewalCapture>> runOnUi) : IAccountRenewer
{
    private static readonly TimeSpan MaxWaitForBrowser = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The site rotates its cookies from scripts that run after the page has loaded.</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(8);

    private static readonly RenewalCapture Unreachable = new(RenewalOutcome.Unreachable, [], null);
    private static readonly RenewalCapture SignedOut = new(RenewalOutcome.SignedOut, [], null);

    public Task<RenewalCapture> RenewAsync(AccountProfileRecord account, CancellationToken ct) =>
        runOnUi(async () =>
        {
            bool started = false;
            try
            {
                return await AccountBrowser.UseAsync(
                    paths,
                    settings(),
                    env =>
                    {
                        started = true;
                        return VisitAsync(env, account, ct);
                    },
                    MaxWaitForBrowser,
                    ct);
            }
            catch (TimeoutException) when (!started)
            {
                return new RenewalCapture(RenewalOutcome.Busy, [], null);
            }
        });

    private static async Task<RenewalCapture> VisitAsync(CoreWebView2Environment env, AccountProfileRecord account, CancellationToken ct)
    {
        CoreWebView2Controller controller = await AccountBrowser.OpenHiddenAsync(env, account.BrowserProfileName!);
        try
        {
            CoreWebView2 core = controller.CoreWebView2;
            core.IsMuted = true;
            core.AddWebResourceRequestedFilter("*://*.googlevideo.com/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", string.Empty);

            return account.Platform == AccountPlatformKind.YouTube
                ? await VisitYouTubeAsync(core, ct)
                : await VisitXAsync(core, ct);
        }
        finally
        {
            controller.Close();
        }
    }

    private static async Task<RenewalCapture> VisitYouTubeAsync(CoreWebView2 core, CancellationToken ct)
    {
        if (!await LoadAsync(core, "https://www.youtube.com/", ct))
        {
            return Unreachable;
        }

        string? loggedIn = await ReadLoggedInAsync(core);
        if (loggedIn == "false")
        {
            // YouTube forgot the session, but the Google one behind it often still works.
            if (!await LoadAsync(core, AccountBrowser.YouTubeSignInUrl(), ct))
            {
                return Unreachable;
            }

            string host = new Uri(core.Source).Host;
            if (host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase))
            {
                return SignedOut;
            }

            loggedIn = await ReadLoggedInAsync(core);
            if (loggedIn == "false")
            {
                return SignedOut;
            }
        }

        // Neither true nor false: a consent or error page, which says nothing about the session.
        return loggedIn == "true" ? await CaptureAsync(core, AccountPlatformKind.YouTube, ct) : Unreachable;
    }

    private static async Task<RenewalCapture> VisitXAsync(CoreWebView2 core, CancellationToken ct)
    {
        if (!await LoadAsync(core, "https://x.com/home", ct))
        {
            return Unreachable;
        }

        RenewalCapture capture = await CaptureAsync(core, AccountPlatformKind.X, ct);
        return capture.Cookies.Any(c => c.Name == "auth_token") ? capture : SignedOut;
    }

    private static async Task<RenewalCapture> CaptureAsync(CoreWebView2 core, AccountPlatformKind platform, CancellationToken ct)
    {
        await Task.Delay(SettleTime, ct);
        AccountIdentity? identity = await AccountBrowser.ReadIdentityAsync(core, platform);
        return new RenewalCapture(RenewalOutcome.SignedIn, await AccountBrowser.CaptureEntriesAsync(core, platform), identity);
    }

    private static Task<string?> ReadLoggedInAsync(CoreWebView2 core) =>
        AccountBrowser.EvaluateAsync(core, "String(window.ytcfg && ytcfg.get && ytcfg.get('LOGGED_IN'))");

    private static async Task<bool> LoadAsync(CoreWebView2 core, string url, CancellationToken ct)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(e.IsSuccess);
        core.NavigationCompleted += OnCompleted;
        try
        {
            core.Navigate(url);
            return await done.Task.WaitAsync(LoadTimeout, ct);
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            core.NavigationCompleted -= OnCompleted;
        }
    }
}
