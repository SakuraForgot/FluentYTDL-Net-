using System.Net;
using System.Text.Json;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

/// <summary>The two side requests that make a video appear sooner: neither may ever get in the way of the real one.</summary>
public sealed class FirstVideoSpeedTests
{
    private const string Page = """ytcfg.set({"INNERTUBE_CONTEXT":{"client":{"remoteHost":"2001:db8::1","visitorData":"Cgt%3D\u003d"}}});""";

    [Fact]
    public async Task Warmer_PreparesBothKindsOfRequest_WithYtDlpsProxyAndTheAddressYouTubeSees()
    {
        using var sb = new TestSandbox();
        using var obs = new ObservabilityService(sb.Paths);
        var settings = new SettingsService(sb.Paths);
        settings.Update(s => s with { ProxyMode = ProxyModeKind.Socks5, ProxyAddress = "127.0.0.1:1080" });
        List<JsonElement> sent = [];
        using var http = new Stub(req =>
        {
            if (req.RequestUri!.Host == "www.youtube.com")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Page) };
            }

            Assert.Equal("http://127.0.0.1:4416/get_pot", req.RequestUri.ToString());
            using JsonDocument doc = JsonDocument.Parse(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            sent.Add(doc.RootElement.Clone());
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        Assert.True(await new PotWarmer(settings, obs, http).WarmAsync("http://127.0.0.1:4416"));

        Assert.Equal(2, sent.Count);
        Assert.All(sent, r => Assert.Equal("Cgt%3D=", r.GetProperty("content_binding").GetString()));
        Assert.All(sent, r => Assert.Equal("socks5h://127.0.0.1:1080", r.GetProperty("proxy").GetString()));
        Assert.False(sent[0].TryGetProperty("innertube_context", out _));
        Assert.Equal("2001:db8::1", sent[1].GetProperty("innertube_context").GetProperty("client").GetProperty("remoteHost").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Warmer_GivesUpQuietly(HttpStatusCode status)
    {
        using var sb = new TestSandbox();
        using var obs = new ObservabilityService(sb.Paths);
        using var http = new Stub(req =>
        {
            Assert.Equal("www.youtube.com", req.RequestUri!.Host);
            return new HttpResponseMessage(status) { Content = new StringContent("<html></html>") };
        });

        Assert.False(await new PotWarmer(new SettingsService(sb.Paths), obs, http).WarmAsync("http://127.0.0.1:4416"));
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=jNQXAC9IVRw&list=PL1234567890", HttpStatusCode.OK, "Me at the zoo")]
    [InlineData("https://www.youtube.com/watch?v=jNQXAC9IVRw", HttpStatusCode.Unauthorized, null)]
    [InlineData("https://x.com/user/status/1234567890123456789", HttpStatusCode.OK, null)]
    public async Task Preview_HasTheTitle_OrNothing(string url, HttpStatusCode status, string? title)
    {
        using var sb = new TestSandbox();
        using var http = new Stub(req =>
        {
            Assert.EndsWith("watch%3Fv%3DjNQXAC9IVRw", req.RequestUri!.AbsoluteUri);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent("""{"title":"Me at the zoo","author_name":"jawed","thumbnail_url":"https://i.ytimg.com/vi/jNQXAC9IVRw/hqdefault.jpg"}"""),
            };
        });

        VideoPreviewResponse preview = await new VideoPreviewReader(new SettingsService(sb.Paths), http).ReadAsync(UrlTargetParser.ParseSingle(url));

        Assert.Equal(title, preview.Title);
        Assert.Equal(title is null, preview.ThumbnailUrl is null);
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
