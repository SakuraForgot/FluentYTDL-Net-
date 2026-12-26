using System.Globalization;
using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;
using Microsoft.Web.WebView2.Core;

namespace FluentYTDL.Host;

/// <param name="Import">Null when the user closed the window or chose <paramref name="NextStep"/>.</param>
internal sealed record SignInOutcome(CookieImportResult? Import, AccountSignInNextStep? NextStep = null);

/// <summary>
/// Signs in inside a new WebView2 profile, saves the cookies via DPAPI, and keeps the profile as the owner
/// of that session. A cancelled sign-in deletes its profile.
/// </summary>
internal static class WebView2AuthDialog
{
    private const string XSignInUrl = "https://x.com/i/flow/login";
    private const int CookiePollIntervalMs = 1000;
    /// <summary>YouTube normally finishes the sign-in within seconds; after that the user has to see the page.</summary>
    private const int HiddenPagePolls = 8;
    private static readonly TimeSpan SuccessPageTime = TimeSpan.FromSeconds(1.2);

    /// <param name="profileId">Account to sign in again, or null to add one.</param>
    public static async Task<SignInOutcome> ShowAndCaptureAsync(
        Form owner,
        AccountPlatformKind platform,
        string? profileId,
        AppPaths paths,
        AppSettings settings,
        string language,
        AuthService authService,
        ObservabilityService observability)
    {
        AccountProfileRecord? requested = profileId is null ? null : await authService.FindProfileAsync(profileId);
        SignInTexts texts = SignInTexts.For(language);
        bool glass = settings.UiMaterial == UiMaterialKind.LiquidGlass;
        SignInPalette palette = SignInPalette.For(SystemAppearance.ResolveIsDark(settings.Theme), glass);

        // Shown before the browser is ready: a background renewal may hold it for some seconds.
        var window = new AccountSignInWindow(owner, platform, requested is not null, texts, palette, glass);
        using var closed = new CancellationTokenSource();
        var outcome = new TaskCompletionSource<SignInOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        window.FormClosed += (_, _) => closed.Cancel();
        window.ImportRequested += () =>
        {
            outcome.TrySetResult(new SignInOutcome(null, AccountSignInNextStep.ImportCookies));
            window.Close();
        };
        window.Show(owner);

        var signIn = new SignIn(window, platform, requested, settings, language, texts, palette, authService, observability, outcome, closed.Token);
        Task<bool> session = AccountBrowser.UseAsync(paths, settings, signIn.RunAsync, ct: closed.Token);
        try
        {
            // The answer comes before the browser has exited and its leftovers are deleted.
            if (await Task.WhenAny(outcome.Task, session) == session)
            {
                await session;
            }

            return outcome.Task.IsCompleted ? await outcome.Task : new SignInOutcome(null);
        }
        catch (OperationCanceledException) when (closed.IsCancellationRequested)
        {
            return outcome.Task.IsCompletedSuccessfully ? await outcome.Task : new SignInOutcome(null);
        }
        finally
        {
            if (!window.IsDisposed)
            {
                window.Close();
            }

            owner.Activate();
            _ = session.ContinueWith(
                t => observability.Log(TraceLogLevel.Warning, "auth", $"Sign-in cleanup failed: {t.Exception?.InnerException?.Message}"),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }
    }

    private sealed class SignIn(
        AccountSignInWindow window,
        AccountPlatformKind platform,
        AccountProfileRecord? requested,
        AppSettings settings,
        string language,
        SignInTexts texts,
        SignInPalette palette,
        AuthService authService,
        ObservabilityService observability,
        TaskCompletionSource<SignInOutcome> outcome,
        CancellationToken closed)
    {
        private readonly string _browserProfile = AccountBrowser.NewProfileName();

        private string StartUrl => platform == AccountPlatformKind.YouTube ? AccountBrowser.YouTubeSignInUrl(language) : XSignInUrl;

        public async Task<bool> RunAsync(CoreWebView2Environment env)
        {
            string? unusedProfile = _browserProfile;
            try
            {
                unusedProfile = await SignInAsync(env);
            }
            catch (Exception ex) when (closed.IsCancellationRequested && ex is not OutOfMemoryException)
            {
                // Closing the window ends the browser under whatever was running.
            }
            finally
            {
                // Before the cleanup, so that the caller does not wait for it.
                outcome.TrySetResult(new SignInOutcome(null));
                if (!window.IsDisposed)
                {
                    window.Close();
                }

                if (unusedProfile is not null)
                {
                    await AccountBrowser.DeleteProfileAsync(env, unusedProfile);
                }
            }

            return true;
        }

        /// <remarks>A closed WebView2 never answers a pending call, so each wait also ends with the window.</remarks>
        /// <returns>The browser profile that is no longer needed.</returns>
        private async Task<string?> SignInAsync(CoreWebView2Environment env)
        {
            closed.ThrowIfCancellationRequested();
            await window.WebView.EnsureCoreWebView2Async(env, AccountBrowser.OptionsFor(env, _browserProfile)).WaitAsync(closed);
            closed.ThrowIfCancellationRequested();
            CoreWebView2 core = window.WebView.CoreWebView2;
            core.Profile.PreferredColorScheme = palette.Dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (!string.IsNullOrEmpty(e.Uri))
                {
                    core.Navigate(e.Uri);
                }
            };
            core.SourceChanged += (_, _) => window.SetAddress(core.Source);
            core.NavigationStarting += (_, _) => window.SetLoading(true);
            core.NavigationCompleted += (_, e) => OnNavigated(core, e);
            core.Navigate(StartUrl);

            while (true)
            {
                await WaitForSessionAsync(core);
                window.SetLoading(true);
                window.ShowStatus(texts.Reading);
                AccountIdentity? identity = await AccountBrowser.ReadIdentityAsync(core, platform).WaitAsync(closed);
                IReadOnlyList<CookieEntryData> cookies = await AccountBrowser.CaptureEntriesAsync(core, platform).WaitAsync(closed);
                window.SetLoading(false);
                closed.ThrowIfCancellationRequested();

                if (requested is not null && AuthService.IsDifferentAccount(requested, identity))
                {
                    bool? add = await window.AskAsync(
                        texts.OtherTitle,
                        string.Format(CultureInfo.CurrentCulture, texts.OtherMessage, requested.Label, identity?.DisplayName ?? identity?.Handle ?? "?"),
                        texts.OtherAccept,
                        texts.OtherReject);
                    closed.ThrowIfCancellationRequested();
                    if (add == false)
                    {
                        core.CookieManager.DeleteAllCookies();
                        window.ShowStatus(texts.Preparing);
                        core.Navigate(StartUrl);
                        continue;
                    }
                }

                // From here the window is not needed: closing it no longer loses the sign-in.
                BrowserSignInResult saved = await authService.SaveBrowserSignInAsync(platform, cookies, identity, _browserProfile, requested?.ProfileId);
                observability.Log(
                    TraceLogLevel.Info,
                    "auth",
                    $"{platform} sign-in saved ({saved.Import.ImportedCookieCount} cookies, id={identity?.ExternalId is not null}, name={identity?.DisplayName is not null}, avatar={identity?.AvatarDataUri is not null}, ok={saved.Import.Success}).");
                if (saved.Import.Success && !window.IsDisposed)
                {
                    string? name = identity?.DisplayName ?? identity?.Handle;
                    window.ShowStatus(
                        name ?? texts.SignedInPlain,
                        texts.Added,
                        DecodeAvatar(identity?.AvatarDataUri),
                        name is null ? "✓" : StringInfo.GetNextTextElement(name).ToUpper(CultureInfo.CurrentCulture));
                    await Task.Delay(SuccessPageTime);
                }

                outcome.TrySetResult(new SignInOutcome(saved.Import));
                return saved.ObsoleteBrowserProfile;
            }
        }

        private async Task WaitForSessionAsync(CoreWebView2 core)
        {
            int polls = 0;
            while (true)
            {
                await Task.Delay(CookiePollIntervalMs, closed);
                if (!Uri.TryCreate(core.Source, UriKind.Absolute, out Uri? url) || !IsSignedInSite(url))
                {
                    polls = 0;
                    continue;
                }

                if (AuthService.HasCompleteSession(platform, await AccountBrowser.CaptureEntriesAsync(core, platform).WaitAsync(closed)))
                {
                    return;
                }

                if (++polls == HiddenPagePolls)
                {
                    window.ShowPage();
                }
            }
        }

        private async void OnNavigated(CoreWebView2 core, CoreWebView2NavigationCompletedEventArgs e)
        {
            // A page that a newer navigation replaced.
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled || window.IsDisposed || outcome.Task.IsCompleted)
            {
                return;
            }

            window.SetLoading(false);
            if (e.IsSuccess || e.HttpStatusCode != 0)
            {
                // YouTube is only passed through on the way to the finished sign-in.
                if (!Uri.TryCreate(core.Source, UriKind.Absolute, out Uri? url) || platform != AccountPlatformKind.YouTube || !IsSignedInSite(url))
                {
                    window.ShowPage();
                }

                return;
            }

            string failedUrl = core.Source;
            observability.Log(TraceLogLevel.Warning, "auth", $"The sign-in page did not load: {e.WebErrorStatus} (proxy mode {settings.ProxyMode}).");
            bool? retry = await window.AskAsync(texts.FailedTitle, texts.FailedMessage, texts.Retry, texts.ProxySettings, isError: true);
            if (retry == true)
            {
                window.ShowStatus(texts.Preparing);
                core.Navigate(failedUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? failedUrl : StartUrl);
            }
            else if (retry == false)
            {
                outcome.TrySetResult(new SignInOutcome(null, AccountSignInNextStep.ProxySettings));
                window.Close();
            }
        }

        private bool IsSignedInSite(Uri url)
        {
            string host = url.Host;
            return platform == AccountPlatformKind.YouTube
                ? host.Equals("www.youtube.com", StringComparison.OrdinalIgnoreCase) || host.Equals("m.youtube.com", StringComparison.OrdinalIgnoreCase)
                : host is "x.com" or "twitter.com" or "www.x.com" or "mobile.x.com";
        }

        private static Image? DecodeAvatar(string? dataUri)
        {
            try
            {
                int comma = dataUri?.IndexOf(',', StringComparison.Ordinal) ?? -1;
                if (comma < 0)
                {
                    return null;
                }

                using var stream = new MemoryStream(Convert.FromBase64String(dataUri![(comma + 1)..]));
                using Image decoded = Image.FromStream(stream);
                return new Bitmap(decoded);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                // A picture format GDI+ cannot read: the initial stands in.
                return null;
            }
        }
    }
}
