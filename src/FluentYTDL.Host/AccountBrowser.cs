using System.Text.Json;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Runtime;
using Microsoft.Web.WebView2.Core;

namespace FluentYTDL.Host;

/// <summary>
/// The WebView2 side of accounts: one user data folder, one profile per account. Only one browser session runs
/// at a time, because all sessions on a folder must share the same proxy arguments. Call on the UI thread.
/// </summary>
internal static class AccountBrowser
{
    /// <summary>Signs in without asking when the Google session is still alive.</summary>
    public static string YouTubeSignInUrl(string language = "zh-CN") =>
        $"https://accounts.google.com/ServiceLogin?service=youtube&uilel=3&passive=true&hl={language}&continue=" +
        $"https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26app%3Ddesktop%26hl%3D{language}%26next%3D%252F";

    /// <summary>Parent for a WebView2 that is never shown.</summary>
    private static readonly IntPtr MessageOnlyWindow = new(-3);

    private const string ProfilePrefix = "acct_";

    /// <summary>WebView2 puts this in front of the profile name on disk.</summary>
    private const string FolderPrefix = "WV2Profile_";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Profiles deleted in the running session, whose folders go once the browser has exited.</summary>
    private static readonly HashSet<string> DeletedProfiles = new(StringComparer.OrdinalIgnoreCase);

    public static string NewProfileName() => ProfilePrefix + Guid.NewGuid().ToString("N")[..16];

    /// <summary>Runs <paramref name="work"/> with an environment on the accounts folder, then waits for the browser to exit.</summary>
    /// <param name="maxWait">How long to wait for another session to end; null waits as long as it takes.</param>
    /// <exception cref="TimeoutException">Another session is still open after <paramref name="maxWait"/>.</exception>
    public static async Task<T> UseAsync<T>(
        AppPaths paths,
        AppSettings settings,
        Func<CoreWebView2Environment, Task<T>> work,
        TimeSpan? maxWait = null,
        CancellationToken ct = default)
    {
        if (!await Gate.WaitAsync(maxWait ?? Timeout.InfiniteTimeSpan, ct))
        {
            throw new TimeoutException("Another account window is open.");
        }

        try
        {
            Directory.CreateDirectory(paths.WebView2AccountsDir);
            string? proxyArg = BuildProxyArg(settings);
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: paths.WebView2AccountsDir,
                options: proxyArg is null ? null : new CoreWebView2EnvironmentOptions(proxyArg));
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            env.BrowserProcessExited += (_, _) => exited.TrySetResult();
            try
            {
                return await work(env);
            }
            finally
            {
                // The next session may need other proxy arguments, which WebView2 rejects while this browser runs.
                await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(4)));
                RemoveDeletedFolders(paths);
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    public static CoreWebView2ControllerOptions OptionsFor(CoreWebView2Environment env, string profileName)
    {
        // A regular profile, not InPrivate: Google only issues LOGIN_INFO and renews sessions in a regular one.
        CoreWebView2ControllerOptions options = env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = false;
        options.ProfileName = profileName;
        return options;
    }

    /// <summary>
    /// Deletes profiles that no account uses. The list is read again once no other session runs, so a sign-in
    /// that is still being saved is never taken for a leftover.
    /// </summary>
    public static async Task<int> DeleteUnusedProfilesAsync(
        AppPaths paths,
        AppSettings settings,
        Func<Task<IReadOnlyList<AccountProfileRecord>>> listAccounts)
    {
        if (FindUnusedProfiles(paths, await listAccounts()).Count == 0)
        {
            return 0;
        }

        return await UseAsync(paths, settings, async env =>
        {
            IReadOnlyList<string> names = FindUnusedProfiles(paths, await listAccounts());
            foreach (string name in names)
            {
                await DeleteProfileAsync(env, name);
            }

            return names.Count;
        });
    }

    /// <summary>Deletes profiles together with the sign-ins inside them.</summary>
    public static Task DeleteProfilesAsync(AppPaths paths, AppSettings settings, IReadOnlyCollection<string> profileNames) =>
        profileNames.Count == 0
            ? Task.CompletedTask
            : UseAsync(paths, settings, async env =>
            {
                foreach (string name in profileNames)
                {
                    await DeleteProfileAsync(env, name);
                }

                return true;
            });

    public static Task<CoreWebView2Controller> OpenHiddenAsync(CoreWebView2Environment env, string profileName) =>
        env.CreateCoreWebView2ControllerAsync(MessageOnlyWindow, OptionsFor(env, profileName));

    public static async Task DeleteProfileAsync(CoreWebView2Environment env, string profileName)
    {
        CoreWebView2Controller controller = await OpenHiddenAsync(env, profileName);
        controller.CoreWebView2.Profile.Delete();
        DeletedProfiles.Add(profileName);
    }

    /// <summary>WebView2 deletes most of a profile but leaves its folder with a few databases.</summary>
    private static void RemoveDeletedFolders(AppPaths paths)
    {
        foreach (string name in DeletedProfiles.Where(n => n.StartsWith(ProfilePrefix, StringComparison.Ordinal)))
        {
            try
            {
                string folder = Path.Combine(paths.WebView2AccountsDir, "EBWebView", FolderPrefix + name);
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still in use: the sweep at the next start finds the folder again.
            }
        }

        DeletedProfiles.Clear();
    }

    /// <summary>Profiles on disk that no account uses: cancelled sign-ins, or an app that closed before cleaning up.</summary>
    private static IReadOnlyList<string> FindUnusedProfiles(AppPaths paths, IEnumerable<AccountProfileRecord> accounts)
    {
        string root = Path.Combine(paths.WebView2AccountsDir, "EBWebView");
        if (!Directory.Exists(root))
        {
            return [];
        }

        HashSet<string> used = accounts
            .Select(a => a.BrowserProfileName)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Directory.EnumerateDirectories(root, FolderPrefix + ProfilePrefix + "*")
            .Select(d => Path.GetFileName(d)[FolderPrefix.Length..])
            .Where(name => !used.Contains(name))
            .ToList();
    }

    public static string? BuildProxyArg(AppSettings settings) => settings.ProxyMode switch
    {
        ProxyModeKind.Off => "--no-proxy-server",
        ProxyModeKind.Http when !string.IsNullOrWhiteSpace(settings.ProxyAddress) =>
            $"--proxy-server={NormalizeProxyScheme(settings.ProxyAddress, "http")}",
        ProxyModeKind.Socks5 when !string.IsNullOrWhiteSpace(settings.ProxyAddress) =>
            $"--proxy-server={NormalizeProxyScheme(settings.ProxyAddress, "socks5")}",
        _ => null,
    };

    public static async Task<IReadOnlyList<CookieEntryData>> CaptureEntriesAsync(
        CoreWebView2 core,
        AccountPlatformKind platform)
    {
        string[] queryUris = platform == AccountPlatformKind.YouTube
            ? ["", "https://www.youtube.com/", "https://accounts.google.com/"]
            : ["", "https://x.com/", "https://twitter.com/"];

        Dictionary<string, CookieEntryData> deduped = new(StringComparer.Ordinal);
        foreach (string queryUri in queryUris)
        {
            List<CoreWebView2Cookie> rawCookies = await core.CookieManager.GetCookiesAsync(queryUri);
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

                string path = string.IsNullOrEmpty(c.Path) ? "/" : c.Path;
                deduped[$"{c.Domain}|{path}|{c.Name}"] = new CookieEntryData(
                    c.Domain,
                    c.Domain.StartsWith('.'),
                    path,
                    c.IsSecure,
                    expires,
                    c.Name,
                    c.Value);
            }
        }

        return deduped.Values.ToList();
    }

    /// <summary>Runs a script and returns its string result, waiting for a promise if it gives one.</summary>
    public static async Task<string?> EvaluateAsync(CoreWebView2 core, string script)
    {
        string request = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["expression"] = script,
            ["awaitPromise"] = true,
            ["returnByValue"] = true,
        });
        string raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", request).WaitAsync(TimeSpan.FromSeconds(15));
        using JsonDocument doc = JsonDocument.Parse(raw);
        return doc.RootElement.GetProperty("result").TryGetProperty("value", out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    /// <summary>
    /// Reads who is signed in from the page. These pages are not a public API, so any failure gives null
    /// and must not fail the sign-in.
    /// </summary>
    public static async Task<AccountIdentity?> ReadIdentityAsync(CoreWebView2 core, AccountPlatformKind platform)
    {
        try
        {
            string? result = await EvaluateAsync(core, platform == AccountPlatformKind.YouTube ? YouTubeIdentityScript : XIdentityScript);
            using JsonDocument inner = JsonDocument.Parse(result ?? "{}");
            string? Get(string name) =>
                inner.RootElement.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            string? avatar = Get("avatar");
            return new AccountIdentity(
                Get("id"),
                Get("name"),
                Get("handle"),
                avatar is { Length: < 100_000 } && avatar.StartsWith("data:image/", StringComparison.Ordinal) ? avatar : null);
        }
        catch (Exception ex) when (ex is TimeoutException or JsonException or KeyNotFoundException or InvalidOperationException
            or ArgumentNullException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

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

    private const string ReadAvatar = """
        const readAvatar = async url => {
          if (!url) return null;
          const blob = await (await fetch(url)).blob();
          return await new Promise(done => { const r = new FileReader(); r.onload = () => done(r.result); r.onerror = () => done(null); r.readAsDataURL(blob); });
        };
        """;

    private const string YouTubeIdentityScript = "(async () => {" + ReadAvatar + """
          const cfg = k => window.ytcfg && ytcfg.get(k);
          const text = t => t ? (t.simpleText || (t.runs || []).map(r => r.text).join('')) || null : null;
          const sync = (cfg('DATASYNC_ID') || '').split('||');
          // Signed-out pages carry an id too, and it belongs to nobody.
          if (!cfg('LOGGED_IN')) return JSON.stringify({});
          const out = { id: cfg('USER_SESSION_ID') || sync[1] || sync[0] || null };
          try {
            const cookie = n => (document.cookie.split('; ').find(c => c.startsWith(n + '=')) || '').slice(n.length + 1);
            const now = Math.floor(Date.now() / 1000), sid = cookie('SAPISID') || cookie('__Secure-3PAPISID');
            const digest = await crypto.subtle.digest('SHA-1', new TextEncoder().encode(`${now} ${sid} ${location.origin}`));
            const hash = [...new Uint8Array(digest)].map(b => b.toString(16).padStart(2, '0')).join('');
            const res = await fetch('/youtubei/v1/account/accounts_list?prettyPrint=false', {
              method: 'POST', credentials: 'include',
              headers: { 'content-type': 'application/json', authorization: `SAPISIDHASH ${now}_${hash}`, 'x-origin': location.origin, 'x-goog-authuser': String(cfg('SESSION_INDEX') || 0) },
              body: JSON.stringify({ context: cfg('INNERTUBE_CONTEXT') }),
            });
            const items = [];
            const walk = v => { if (v && typeof v === 'object') for (const k in v) { if (k === 'accountItem' || k === 'accountItemRenderer') items.push(v[k]); walk(v[k]); } };
            walk(await res.json());
            const me = items.find(i => i.isSelected) || items[0];
            if (me) {
              out.name = text(me.accountName);
              out.handle = [text(me.channelHandle), text(me.accountByline)].find(t => t && t.startsWith('@')) || null;
              const photos = (me.accountPhoto && me.accountPhoto.thumbnails) || [];
              out.avatar = await readAvatar(photos.length ? photos[photos.length - 1].url : null).catch(() => null);
            }
          } catch { }
          return JSON.stringify(out);
        })()
        """;

    private const string XIdentityScript = "(async () => {" + ReadAvatar + """
          const twid = decodeURIComponent((document.cookie.split('; ').find(c => c.startsWith('twid=')) || '').slice(5));
          const out = { id: (twid.match(/\d+/) || [null])[0] };
          for (let i = 0; i < 20 && !out.handle; i++) {
            const box = document.querySelector('[data-testid="SideNav_AccountSwitcher_Button"]');
            const lines = box ? box.innerText.split('\n').map(s => s.trim()).filter(Boolean) : [];
            out.handle = lines.find(s => s.startsWith('@')) || null;
            out.name = lines.find(s => !s.startsWith('@')) || null;
            const img = box && box.querySelector('img');
            if (out.handle) out.avatar = await readAvatar(img && img.src).catch(() => null);
            else await new Promise(r => setTimeout(r, 250));
          }
          return JSON.stringify(out);
        })()
        """;
}
