using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace FluentYTDL.Host;

/// <summary>
/// Opens an isolated, private WebView2 authentication window in
/// <c>&lt;AppRoot&gt;\data\webview2\auth\session_*</c> bound to the active proxy settings,
/// captures verified cookies via DPAPI, and purges the temporary browser directory after exit.
/// </summary>
internal static class WebView2AuthDialog
{
    private const string YouTubeSigninHandshakeUrl =
        "https://www.youtube.com/signin?action_handle_signin=true&app=desktop&hl=zh-CN&next=%2Frobots.txt";

    private const string YouTubeEntryLoginUrl =
        "https://accounts.google.com/ServiceLogin?service=youtube&uilel=3&passive=true&hl=zh-CN&continue=" +
        "https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26app%3Ddesktop%26hl%3Dzh-CN%26next%3D%252Frobots.txt";

    private const string XEntryLoginUrl = "https://x.com/i/flow/login";

    public static async Task<CookieImportResult?> ShowAndCaptureAsync(
        Form owner,
        AccountPlatformKind platform,
        string accountLabel,
        AppPaths paths,
        AppSettings settings,
        AuthService authService,
        ObservabilityService observability)
    {
        string sessionDir = Path.Combine(paths.WebView2AuthRoot, $"session_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{Guid.NewGuid():N}"[..24]);
        Directory.CreateDirectory(sessionDir);

        string? proxyArg = BuildWebViewProxyArg(settings);
        CoreWebView2EnvironmentOptions? envOpts = proxyArg is not null
            ? new CoreWebView2EnvironmentOptions(proxyArg)
            : null;

        CoreWebView2Environment authEnv = await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: sessionDir,
            options: envOpts);

        var browserExitedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        authEnv.BrowserProcessExited += (_, _) => browserExitedTcs.TrySetResult();

        var completionTcs = new TaskCompletionSource<CookieImportResult?>(TaskCreationOptions.RunContinuationsAsynchronously);

        bool isDark = SystemAppearance.ResolveIsDark(settings.Theme);
        using var loginForm = new AuthChromeForm
        {
            Text = BuildTitle(platform, settings.ProxyMode, proxyArg),
            Size = new Size(960, 720),
            MinimumSize = new Size(680, 520),
            StartPosition = FormStartPosition.CenterParent,
        };
        if (owner?.Icon is not null)
        {
            loginForm.Icon = owner.Icon;
        }
        loginForm.SetThemeAndBackdrop(isDark, "mica");

        void SyncHeaderPadding()
        {
            int h = loginForm.GetBareHeaderHeight();
            if (loginForm.Padding.Top != h)
            {
                loginForm.Padding = new Padding(0, h, 0, 0);
            }
        }
        SyncHeaderPadding();
        loginForm.Shown += (_, _) => SyncHeaderPadding();
        loginForm.DpiChanged += (_, _) => SyncHeaderPadding();
        loginForm.SizeChanged += (_, _) => SyncHeaderPadding();

        var rootPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = isDark ? Color.FromArgb(255, 24, 24, 28) : Color.FromArgb(255, 248, 249, 251),
        };
        var webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = isDark ? Color.FromArgb(255, 24, 24, 28) : Color.White,
        };
        rootPanel.Controls.Add(webView);

        if (platform == AccountPlatformKind.X)
        {
            var hintBar = new Label
            {
                Dock = DockStyle.Top,
                Height = 32,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(12, 0, 12, 0),
                BackColor = isDark ? Color.FromArgb(255, 36, 42, 54) : Color.FromArgb(255, 238, 242, 247),
                ForeColor = isDark ? Color.FromArgb(255, 226, 232, 240) : Color.FromArgb(255, 30, 41, 59),
                Text = "X 登录提示：内置安全登录不支持 Google / Apple 快捷登录，请使用账号/邮箱与密码登录。",
            };
            rootPanel.Controls.Add(hintBar);
        }

        loginForm.Controls.Add(rootPanel);
        loginForm.FormClosed += (_, _) => completionTcs.TrySetResult(null);
        loginForm.Show(owner);

        CoreWebView2ControllerOptions ctrlOpts = authEnv.CreateCoreWebView2ControllerOptions();
        ctrlOpts.IsInPrivateModeEnabled = true;
        ctrlOpts.ProfileName = $"auth_{platform.ToString().ToLowerInvariant()}";

        await webView.EnsureCoreWebView2Async(authEnv, ctrlOpts);
        CoreWebView2 core = webView.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (!string.IsNullOrEmpty(args.Uri))
            {
                core.Navigate(args.Uri);
            }
        };

        bool exported = false;
        bool bouncedSignin = false;

        if (platform == AccountPlatformKind.YouTube)
        {
            core.NavigationStarting += (_, args) =>
            {
                if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri))
                {
                    return;
                }

                if (uri.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase)
                    || uri.Host.Equals("accounts.youtube.com", StringComparison.OrdinalIgnoreCase)
                    || uri.Host.Equals("consent.youtube.com", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (uri.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase))
                {
                    string path = uri.AbsolutePath;
                    if (path.Equals("/robots.txt", StringComparison.OrdinalIgnoreCase)
                        || path.StartsWith("/signin", StringComparison.OrdinalIgnoreCase)
                        || path.StartsWith("/account", StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    args.Cancel = true;
                    if (!bouncedSignin)
                    {
                        bouncedSignin = true;
                        core.Navigate(YouTubeSigninHandshakeUrl);
                    }
                    else
                    {
                        core.Navigate("https://www.youtube.com/robots.txt");
                    }
                }
            };

            core.NavigationCompleted += async (_, args) =>
            {
                if (exported || !args.IsSuccess)
                {
                    return;
                }

                if (!Uri.TryCreate(core.Source, UriKind.Absolute, out Uri? curr)
                    || !curr.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)
                    || !curr.AbsolutePath.Equals("/robots.txt", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                IReadOnlyList<CookieEntryData> entries = await CaptureEntriesAsync(core);
                if (!AuthService.HasValidCoreMarker(AccountPlatformKind.YouTube, entries))
                {
                    if (!bouncedSignin)
                    {
                        bouncedSignin = true;
                        core.Navigate(YouTubeSigninHandshakeUrl);
                    }

                    return;
                }

                exported = true;
                CookieImportResult result = await authService.SaveCapturedCookiesAsync(
                    AccountPlatformKind.YouTube,
                    accountLabel,
                    entries);
                observability.Log(
                    TraceLogLevel.Info,
                    "auth",
                    $"Captured YouTube auth cookies ({result.ImportedCookieCount} entries, ok={result.Success}).");
                completionTcs.TrySetResult(result);
                loginForm.Close();
            };

            core.Navigate(YouTubeEntryLoginUrl);
        }
        else
        {
            core.NavigationCompleted += async (_, args) =>
            {
                if (exported || !args.IsSuccess)
                {
                    return;
                }

                IReadOnlyList<CookieEntryData> entries = await CaptureEntriesAsync(core);
                if (!AuthService.HasValidCoreMarker(AccountPlatformKind.X, entries))
                {
                    return;
                }

                exported = true;
                CookieImportResult result = await authService.SaveCapturedCookiesAsync(
                    AccountPlatformKind.X,
                    accountLabel,
                    entries);
                observability.Log(
                    TraceLogLevel.Info,
                    "auth",
                    $"Captured X auth cookies ({result.ImportedCookieCount} entries, ok={result.Success}).");
                completionTcs.TrySetResult(result);
                loginForm.Close();
            };

            core.Navigate(XEntryLoginUrl);
        }

        CookieImportResult? finalResult = await completionTcs.Task;
        webView.Dispose();
        _ = await PurgeSessionDirAsync(browserExitedTcs.Task, sessionDir);
        return finalResult;
    }

    private static async Task<IReadOnlyList<CookieEntryData>> CaptureEntriesAsync(CoreWebView2 core)
    {
        List<CoreWebView2Cookie> rawCookies = await core.CookieManager.GetCookiesAsync("");
        List<CookieEntryData> result = new(rawCookies.Count);
        foreach (CoreWebView2Cookie c in rawCookies)
        {
            if (string.IsNullOrEmpty(c.Domain) || string.IsNullOrEmpty(c.Name))
            {
                continue;
            }

            long expires = 0;
            if (!c.IsSession && c.Expires.Year is >= 2000 and <= 3000)
            {
                DateTime utc = c.Expires.Kind == DateTimeKind.Utc ? c.Expires : c.Expires.ToUniversalTime();
                long unix = new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds();
                expires = unix > 0 ? unix : 0;
            }

            result.Add(new CookieEntryData(
                c.Domain,
                c.Domain.StartsWith('.'),
                string.IsNullOrEmpty(c.Path) ? "/" : c.Path,
                c.IsSecure,
                expires,
                c.Name,
                c.Value));
        }

        return result;
    }

    private static string? BuildWebViewProxyArg(AppSettings settings) => settings.ProxyMode switch
    {
        ProxyModeKind.Off => "--no-proxy-server",
        ProxyModeKind.Http when !string.IsNullOrWhiteSpace(settings.ProxyAddress) =>
            $"--proxy-server={NormalizeProxyScheme(settings.ProxyAddress, "http")}",
        ProxyModeKind.Socks5 when !string.IsNullOrWhiteSpace(settings.ProxyAddress) =>
            $"--proxy-server={NormalizeProxyScheme(settings.ProxyAddress, "socks5")}",
        _ => null,
    };

    private static string NormalizeProxyScheme(string raw, string defaultScheme)
    {
        string trimmed = raw.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            return trimmed.StartsWith("socks5h://", StringComparison.OrdinalIgnoreCase)
                ? "socks5://" + trimmed[10..]
                : trimmed;
        }

        return $"{defaultScheme}://{trimmed}";
    }

    private static string BuildTitle(AccountPlatformKind platform, ProxyModeKind mode, string? proxyArg)
    {
        string plat = platform == AccountPlatformKind.X ? "X (Twitter)" : "Google / YouTube";
        return mode switch
        {
            ProxyModeKind.Off => $"{plat} 独立登录 (无代理直连)",
            ProxyModeKind.System => $"{plat} 独立登录 (跟随系统代理)",
            _ => $"{plat} 独立登录 ({proxyArg ?? "custom"})",
        };
    }

    private static async Task<bool> PurgeSessionDirAsync(Task exitedTask, string sessionDir)
    {
        try
        {
            await exitedTask.WaitAsync(TimeSpan.FromSeconds(4));
        }
        catch (TimeoutException)
        {
            // Proceed to retry deletion anyway.
        }

        for (int i = 0; i < 20; i++)
        {
            try
            {
                if (Directory.Exists(sessionDir))
                {
                    Directory.Delete(sessionDir, recursive: true);
                }

                return !Directory.Exists(sessionDir);
            }
            catch
            {
                await Task.Delay(120);
            }
        }

        return !Directory.Exists(sessionDir);
    }

    private sealed class AuthChromeForm : ModernChromeForm
    {
        public int GetBareHeaderHeight()
        {
            Rectangle cap = GetCaptionStripRect();
            return cap.Height > 0
                ? cap.Height + 1
                : Math.Max(38, (int)Math.Round(38 * (DeviceDpi / 96.0f)));
        }
    }
}
