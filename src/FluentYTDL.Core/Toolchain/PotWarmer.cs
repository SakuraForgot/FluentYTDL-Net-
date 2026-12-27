using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Settings;

namespace FluentYTDL.Core.Toolchain;

/// <summary>
/// Has the POT server do its slow first step before the user needs a token. The server keeps the result under a
/// key taken from the request, and yt-dlp's requests come in two kinds: TV clients send only the proxy, web clients
/// also the public address YouTube reported. Each kind needs its own preparation, with exactly yt-dlp's values.
/// Best effort: without it the first video is only slower.
/// </summary>
public sealed partial class PotWarmer(
    SettingsService settings,
    ObservabilityService observability,
    HttpMessageHandler? customHandler = null)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public async Task<bool> WarmAsync(string potBaseUrl, CancellationToken ct = default)
    {
        try
        {
            string page;
            using (HttpClient youtube = CreateClient(useProxy: true))
            {
                page = await youtube.GetStringAsync("https://www.youtube.com/", ct).ConfigureAwait(false);
            }

            IReadOnlyList<string> requests = BuildRequests(page, ReadYtDlpProxy(settings.GetSnapshot()));
            if (requests.Count == 0)
            {
                observability.Log(TraceLogLevel.Debug, "pot.warm", "YouTube's page had no client address; skipped.");
                return false;
            }

            using HttpClient server = CreateClient(useProxy: false);
            foreach (string body in requests)
            {
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                using HttpResponseMessage resp = await server.PostAsync($"{potBaseUrl}/get_pot", content, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
            }

            observability.Log(TraceLogLevel.Info, "pot.warm", "Token service prepared.");
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            observability.Log(TraceLogLevel.Debug, "pot.warm", $"Skipped: {ex.GetType().Name}.");
            return false;
        }
    }

    /// <summary>Null for a system proxy: yt-dlp and the POT server both look that one up themselves.</summary>
    private static string? ReadYtDlpProxy(AppSettings current)
    {
        List<string> args = [];
        DiscoveryCommandBuilder.ApplyProxyArgs(args, current);
        return args.Count == 2 && args[1].Length > 0 ? args[1] : null;
    }

    private static IReadOnlyList<string> BuildRequests(string youtubePage, string? proxy)
    {
        if (ReadValue(RemoteHostRegex(), youtubePage) is not string address
            || ReadValue(VisitorDataRegex(), youtubePage) is not string visitorData)
        {
            return [];
        }

        var tv = new JsonObject { ["content_binding"] = visitorData, ["proxy"] = proxy, ["bypass_cache"] = true };
        var web = new JsonObject
        {
            ["content_binding"] = visitorData,
            ["proxy"] = proxy,
            ["bypass_cache"] = true,
            ["innertube_context"] = new JsonObject
            {
                ["client"] = new JsonObject { ["remoteHost"] = address, ["visitorData"] = visitorData },
            },
        };
        return [tv.ToJsonString(), web.ToJsonString()];
    }

    private static string? ReadValue(Regex regex, string page)
    {
        Match m = regex.Match(page);
        if (!m.Success)
        {
            return null;
        }

        using JsonDocument value = JsonDocument.Parse(m.Groups[1].Value);
        return value.RootElement.GetString();
    }

    private HttpClient CreateClient(bool useProxy)
    {
        HttpMessageHandler handler = customHandler ?? CreateHandler(useProxy);
        var client = new HttpClient(handler, disposeHandler: customHandler is null) { Timeout = Timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(ThumbnailProber.BrowserUserAgent);
        return client;
    }

    private SocketsHttpHandler CreateHandler(bool useProxy)
    {
        if (!useProxy)
        {
            return new SocketsHttpHandler { UseProxy = false };
        }

        SocketsHttpHandler handler = ComponentHttpDownloader.CreateOwnedHandler(settings.GetSnapshot(), allowAutoRedirect: true);
        handler.AutomaticDecompression = DecompressionMethods.All;
        return handler;
    }

    [GeneratedRegex("""
        "remoteHost":("[^"]+")
        """)]
    private static partial Regex RemoteHostRegex();

    [GeneratedRegex("""
        "visitorData":("[^"]+")
        """)]
    private static partial Regex VisitorDataRegex();
}
