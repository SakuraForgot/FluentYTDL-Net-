using System.Net;
using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

/// <summary>Version numbers with long suffixes, taken from real releases, and what is decided from them.</summary>
public sealed class ToolVersionTests
{
    private const string OldPackage = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string NewPackage = "2222222222222222222222222222222222222222222222222222222222222222";

    [Theory]
    // FFmpeg: the commit count decides, not the day.
    [InlineData(ExternalToolKind.Ffmpeg, "N-127276-g8e9db1f152-20261010", "N-131086-gad382e70c0-20261229", "Newer")]
    [InlineData(ExternalToolKind.Ffmpeg, "N-130073-g2a475454f8-20261216", "N-130108-ga969c0ca8a-20261216", "Newer")]
    [InlineData(ExternalToolKind.Ffmpeg, "N-130108-ga969c0ca8a-20261216", "N-130073-g2a475454f8-20261216", "Older")]
    [InlineData(ExternalToolKind.Ffmpeg, "N-131086-gad382e70c0-20261228", "N-131086-gad382e70c0-20261229", "Same")]
    [InlineData(ExternalToolKind.Ffmpeg, "N-131086-gad382e70c0-20261201", "N-131086-gad382e70c0-20261229", "Newer")]
    [InlineData(ExternalToolKind.Ffmpeg, "N-127276-g8e9db1f152-20261010", "20261229", "Newer")]
    [InlineData(ExternalToolKind.Ffmpeg, "n8.0-16-gd8605a6b55-20251014", "N-131086-gad382e70c0-20261229", "Unknown")]
    [InlineData(ExternalToolKind.Ffmpeg, "8.0-full_build-www.gyan.dev", "N-131086-gad382e70c0-20261229", "Unknown")]
    [InlineData(ExternalToolKind.Ffmpeg, "N-127276-g8e9db1f152-20261010", "latest", "Unknown")]
    // yt-dlp: nightly and master carry the time of day; an older release is no update.
    [InlineData(ExternalToolKind.YtDlp, "2026.12.17.224451", "2026.12.17.232519", "Newer")]
    [InlineData(ExternalToolKind.YtDlp, "2026.12.22.232701", "2026.12.18.232715", "Older")]
    [InlineData(ExternalToolKind.YtDlp, "2026.12.12", "2026.12.12", "Same")]
    [InlineData(ExternalToolKind.YtDlp, "custom build", "2026.12.12", "Unknown")]
    // Deno and the verification component: a prerelease is below its release.
    [InlineData(ExternalToolKind.Deno, "2.9.7", "2.9.10", "Newer")]
    [InlineData(ExternalToolKind.Deno, "2.10.0-rc.1", "2.10.0", "Newer")]
    [InlineData(ExternalToolKind.Deno, "2.10.0", "2.10.0-rc.1", "Older")]
    [InlineData(ExternalToolKind.Deno, "2.10.0-rc.2", "2.10.0-rc.10", "Newer")]
    [InlineData(ExternalToolKind.Deno, "2.10.0+abc123", "2.10.0", "Same")]
    [InlineData(ExternalToolKind.PotProvider, "2.0.2", "v2.0.2", "Same")]
    // AtomicParsley: date and time decide, the commit confirms.
    [InlineData(ExternalToolKind.AtomicParsley, "20240608.083822.1ed9031", "20240608.083822.1ed9031", "Same")]
    [InlineData(ExternalToolKind.AtomicParsley, "20221229.172126.d813aa6", "20240608.083822.1ed9031", "Newer")]
    [InlineData(ExternalToolKind.AtomicParsley, "20240608.083822.d813aa6", "20240608.083822.1ed9031", "Unknown")]
    public void LatestIsComparedWithInstalled(ExternalToolKind kind, string installed, string latest, string expected) =>
        Assert.Equal(expected, ToolVersions.Compare(kind, installed, latest).ToString());

    [Theory]
    [InlineData("ffmpeg-N-131086-gad382e70c0-win64-gpl.zip", "autobuild-2026-12-29-02-25", "N-131086-gad382e70c0-20261229")]
    [InlineData("ffmpeg-master-latest-win64-gpl.zip", "autobuild-2026-12-29-02-25", "20261229")]
    [InlineData("ffmpeg-master-latest-win64-gpl.zip", "latest", null)]
    public void FfmpegReleaseVersion_ComesFromTheFileAndTheTag(string asset, string tag, string? expected) =>
        Assert.Equal(expected, FfmpegReleases.DescribeVersion(tag, tag, asset));

    [Fact]
    public async Task Ffmpeg_UsesTheNewestNumberedBuild_NotTheMovingLatest()
    {
        using var sb = new TestSandbox();
        string? asked = null;
        using var handler = new StubHttpMessageHandler(req =>
        {
            asked = req.RequestUri!.PathAndQuery;
            return Json($"[{Release("latest", "Latest Auto-Build (2026-12-29 02:25)", "ffmpeg-master-latest-win64-gpl.zip", "2026-12-29T02:35:17Z")}," +
                $"{Release("autobuild-2026-12-27-19-04", "Auto-Build 2026-12-27 19:04", "ffmpeg-N-130994-gbce9601cf5-win64-gpl.zip", "2026-12-27T19:04:43Z")}," +
                $"{Release("autobuild-2026-12-29-02-25", "Auto-Build 2026-12-29 02:25", "ffmpeg-N-131086-gad382e70c0-win64-gpl.zip", "2026-12-29T02:25:50Z")}]");
        });
        using var http = new HttpClient(handler);
        ToolchainManager manager = Manager(sb, http, "unused");

        ToolReleaseCheckResult res = await manager.CheckToolUpdateAsync(ExternalToolKind.Ffmpeg, forceRefresh: true);

        Assert.StartsWith("/repos/yt-dlp/FFmpeg-Builds/releases?", asked, StringComparison.Ordinal);
        Assert.Equal("N-131086-gad382e70c0-20261229", res.LatestVersion);
        Assert.Equal("https://example.invalid/autobuild-2026-12-29-02-25/ffmpeg-N-131086-gad382e70c0-win64-gpl.zip", res.DownloadUrl);
        Assert.Equal("autobuild-2026-12-29-02-25", res.LatestReleaseTag);
        Assert.Equal(DateTimeOffset.Parse("2026-12-29T02:25:50Z"), res.LatestPublishedAtUtc);

        // The cached answer says the same.
        Assert.Equal(res with { FromCache = true }, await manager.CheckToolUpdateAsync(ExternalToolKind.Ffmpeg) with { CheckedAtUtc = res.CheckedAtUtc });
    }

    [Theory]
    [InlineData("N-131086-gad382e70c0-20261229", ToolUpdateVerdict.UpToDate)]
    [InlineData("N-130785-g19653953bc-20261225", ToolUpdateVerdict.OptionalUpdate)]
    [InlineData("N-127276-g8e9db1f152-20261010", ToolUpdateVerdict.Update)]
    [InlineData("n8.0-16-gd8605a6b55-20251014", ToolUpdateVerdict.Unknown)]
    public void Ffmpeg_NewBuildsWithinAMonthAreOptional(string installed, ToolUpdateVerdict expected)
    {
        ToolReleaseCheckResult res = Decide(ExternalToolKind.Ffmpeg, installed, null, "N-131086-gad382e70c0-20261229");

        Assert.Equal(expected, res.Verdict);
        Assert.Equal(expected == ToolUpdateVerdict.Update, res.UpdateAvailable);
    }

    [Fact]
    public void Ffmpeg_WithoutARecordOfItsOrigin_IsNotCalledAnOwnBuild()
    {
        const string version = "N-131086-gad382e70c0-20261229";
        Assert.Equal("ffmpeg_source_unconfirmed", Decide(ExternalToolKind.Ffmpeg, version, null, version).StatusCode);
        Assert.Null(Decide(ExternalToolKind.Ffmpeg, version, Manifest(version, "yt-dlp/FFmpeg-Builds", null), version).StatusCode);
    }

    [Fact]
    public void YtDlp_OlderReleaseIsNoUpdate_AndUnreadableIsNotGuessed()
    {
        Assert.Equal(ToolUpdateVerdict.UpToDate, Decide(ExternalToolKind.YtDlp, "2026.12.13", null, "2026.12.12").Verdict);
        Assert.Equal(ToolUpdateVerdict.Unknown, Decide(ExternalToolKind.YtDlp, "custom build", null, "2026.12.12").Verdict);
        // The time the installed release was published settles what the number does not.
        ToolInstallManifest older = Manifest("custom build", "yt-dlp/yt-dlp", DateTimeOffset.Parse("2026-12-01T00:00:00Z"));
        Assert.Equal(ToolUpdateVerdict.Update, Decide(ExternalToolKind.YtDlp, "custom build", older, "2026.12.12").Verdict);
    }

    [Fact]
    public void Sabr_AnEarlierBuildThanTheInstalledOneIsNoUpdate()
    {
        ToolInstallManifest newer = Manifest("2026.12.13", "SakuraForgot/yt-dlp-sabr-fix", DateTimeOffset.Parse("2026-12-30T00:00:00Z")) with { Channel = "sabr" };
        Assert.Equal(ToolUpdateVerdict.UpToDate, Decide(ExternalToolKind.YtDlp, "2026.12.13", newer, "2026.12.13", "sabr").Verdict);

        ToolInstallManifest older = newer with { PublishedAtUtc = DateTimeOffset.Parse("2026-12-01T00:00:00Z") };
        Assert.Equal(ToolUpdateVerdict.Update, Decide(ExternalToolKind.YtDlp, "2026.12.13", older, "2026.12.13", "sabr").Verdict);
    }

    [Fact]
    public void Manifest_RemembersWhichReleaseWasInstalled()
    {
        using var sb = new TestSandbox();
        ToolInstallManifest written = Manifest("N-131086-gad382e70c0-20261229", "yt-dlp/FFmpeg-Builds", DateTimeOffset.Parse("2026-12-29T02:25:50Z"));
        written.Write(sb.Paths.TempDir);

        Assert.Equal(written, ToolInstallManifest.TryRead(sb.Paths.TempDir));
    }

    private static ToolInstallManifest Manifest(string version, string source, DateTimeOffset? published) =>
        new(version, "stable", OldPackage, DateTimeOffset.Parse("2026-12-20T00:00:00Z"), source, "some-tag", published);

    private static ToolReleaseCheckResult Decide(ExternalToolKind kind, string installed, ToolInstallManifest? manifest, string latest, string channel = "stable") =>
        ToolUpdateDecision.Decide(
            kind,
            channel,
            new ToolReleaseLookup(latest, "https://example.invalid/x", null, NewPackage, false, null, false, DateTimeOffset.UtcNow, "release-tag", DateTimeOffset.Parse("2026-12-29T02:25:50Z")),
            new InstalledToolState(installed, manifest, PendingApply: false, FfprobeHealthy: true, ExeSha256: OldPackage, PotStatusCode: null));

    private static ToolchainManager Manager(TestSandbox sb, HttpClient http, string firstLine) => new(sb.Paths, httpClient: http)
    {
        ProcessRunnerOverride = (_, _, _, _) => Task.FromResult(new ProcessRunResult(0, false, [firstLine])),
    };

    private static string Release(string tag, string name, string asset, string published) => JsonSerializer.Serialize(new
    {
        tag_name = tag,
        name,
        published_at = published,
        assets = new[] { new { name = asset, browser_download_url = $"https://example.invalid/{tag}/{asset}" } },
    });

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
