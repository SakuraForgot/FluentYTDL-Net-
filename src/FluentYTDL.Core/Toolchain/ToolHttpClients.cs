using System.Globalization;
using System.Net.Http.Headers;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;

namespace FluentYTDL.Core.Toolchain;

/// <summary>Creates the HTTP clients used to check and download tools, with the user's proxy.</summary>
/// <param name="injected">Replaces every client in tests.</param>
internal sealed class ToolHttpClients(HttpClient? injected, SettingsService? settings)
{
    public HttpClient Acquire(TimeSpan timeout, out bool ownsClient, bool allowAutoRedirect = true)
    {
        if (injected is not null)
        {
            ownsClient = false;
            return injected;
        }

        ownsClient = true;
        SocketsHttpHandler handler = ComponentHttpDownloader.CreateOwnedHandler(settings?.GetSnapshot(), allowAutoRedirect);
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"FluentYTDL/{AppVersionInfo.Current} (+https://github.com/SakuraForgot/FluentYTDL-Net-)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static int? TryParseRateLimitResetSeconds(HttpResponseHeaders headers)
    {
        if (headers.TryGetValues("X-RateLimit-Reset", out IEnumerable<string>? values)
            && long.TryParse(values.FirstOrDefault(), CultureInfo.InvariantCulture, out long epoch))
        {
            long delta = epoch - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return (int)Math.Max(0, delta);
        }

        return null;
    }
}
