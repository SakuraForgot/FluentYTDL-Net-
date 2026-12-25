using System.Net;
using FluentYTDL.Contracts.Settings;

namespace FluentYTDL.Core.Settings;

/// <summary>
/// Resolves whether a yt-dlp invocation will actually route traffic through a proxy,
/// including Windows/environment system proxies when <see cref="ProxyModeKind.System"/> is selected.
/// </summary>
public static class EffectiveProxyDetector
{
    private static readonly Uri DefaultProbeUri = new("https://www.youtube.com/");
    private static readonly string[] ProxyEnvVars =
    [
        "HTTPS_PROXY",
        "https_proxy",
        "HTTP_PROXY",
        "http_proxy",
        "ALL_PROXY",
        "all_proxy",
    ];

    public static bool HasEffectiveProxy(
        AppSettings settings,
        Uri? probeUri = null,
        IWebProxy? systemProxy = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.ProxyMode == ProxyModeKind.Off)
        {
            return false;
        }

        if (settings.ProxyMode is ProxyModeKind.Http or ProxyModeKind.Socks5
            && !string.IsNullOrWhiteSpace(settings.ProxyAddress))
        {
            return true;
        }

        Func<string, string?> env = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        string? noProxy = env("NO_PROXY") ?? env("no_proxy");
        if (!string.Equals(noProxy?.Trim(), "*", StringComparison.Ordinal))
        {
            foreach (string varName in ProxyEnvVars)
            {
                if (!string.IsNullOrWhiteSpace(env(varName)))
                {
                    return true;
                }
            }
        }

        try
        {
            Uri target = probeUri ?? DefaultProbeUri;
            IWebProxy proxy = systemProxy ?? HttpClient.DefaultProxy;
            if (proxy.IsBypassed(target))
            {
                return false;
            }

            Uri? resolved = proxy.GetProxy(target);
            if (resolved is null)
            {
                return false;
            }

            return !string.Equals(resolved.Host, target.Host, StringComparison.OrdinalIgnoreCase)
                || resolved.Port != target.Port
                || !string.Equals(resolved.Scheme, target.Scheme, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
