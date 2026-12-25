using FluentYTDL.Contracts.Routing;
using FluentYTDL.Core.Routing;

namespace FluentYTDL.Core.Tests;

public sealed class UrlTargetParserTests
{
    [Theory]
    [InlineData("https://example.invalid/?next=youtube.com")]
    [InlineData("https://youtube.com.example.invalid/watch?v=87DyyMV0kCY")]
    [InlineData("https://faketwitter.com/user/status/123456")]
    public void HostValidation_RejectsSpoofedQueryOrSubdomainLookalikes(string url)
    {
        ParsedUrlTarget result = UrlTargetParser.ParseSingle(url);

        Assert.False(result.Accepted);
        Assert.Equal(PlatformKind.Unknown, result.Platform);
        Assert.Equal(UrlTargetKind.Unsupported, result.TargetKind);
        Assert.Equal("unsupported_platform", result.RejectionCode);
    }

    [Fact]
    public void CompositeWatchAndPlaylistLink_PreservesBothIdsAndDefaultsToSingleVideo()
    {
        ParsedUrlTarget std = UrlTargetParser.ParseSingle(
            "https://www.youtube.com/watch?v=WhWc3b3KhnY&list=PL1234567890&t=1m35s&si=abc");

        Assert.True(std.Accepted);
        Assert.Equal(PlatformKind.Youtube, std.Platform);
        Assert.Equal(UrlTargetKind.YtVideoInPlaylist, std.TargetKind);
        Assert.Equal("WhWc3b3KhnY", std.VideoId);
        Assert.Equal("PL1234567890", std.ListId);
        Assert.Equal(PlaylistKind.Standard, std.ListKind);
        Assert.Equal(95, std.StartTimestampSeconds);
        Assert.Equal(DisambiguationScope.SingleVideo, std.SuggestedDefaultScope);
        Assert.DoesNotContain("si=", std.NormalizedUrl, StringComparison.Ordinal);

        ParsedUrlTarget mix = UrlTargetParser.ParseSingle(
            "https://youtu.be/WhWc3b3KhnY?list=RDMMWhWc3b3KhnY");
        Assert.True(mix.Accepted);
        Assert.Equal(UrlTargetKind.YtVideoInPlaylist, mix.TargetKind);
        Assert.Equal(PlaylistKind.MixRadio, mix.ListKind);
        Assert.Equal(DisambiguationScope.SingleVideo, mix.SuggestedDefaultScope);
    }

    [Fact]
    public void ChannelTabsAndCustomShortPath_AreDistinguishedWithoutCrossRoute()
    {
        ParsedUrlTarget shortsTab = UrlTargetParser.ParseSingle("https://www.youtube.com/@Google/shorts");
        Assert.True(shortsTab.Accepted);
        Assert.Equal(UrlTargetKind.YtChannel, shortsTab.TargetKind);
        Assert.Equal("@Google", shortsTab.ChannelIdentifier);
        Assert.Equal(ChannelTabKind.Shorts, shortsTab.ChannelTab);
        Assert.True(shortsTab.IsShortsPath);
        Assert.False(shortsTab.NeedsRemoteProbe);

        ParsedUrlTarget custom = UrlTargetParser.ParseSingle("https://www.youtube.com/LinusTechTips");
        Assert.True(custom.Accepted);
        Assert.Equal(UrlTargetKind.YtCustomPath, custom.TargetKind);
        Assert.True(custom.NeedsRemoteProbe);
        Assert.Equal("LinusTechTips", custom.ChannelIdentifier);
    }

    [Fact]
    public void XMirrorsAndRejectRules_NormalizeAndRejectNonTweetRoutes()
    {
        ParsedUrlTarget mirror = UrlTargetParser.ParseSingle(
            "https://fxtwitter.com/jack/status/20?s=20&t=tracking_token");
        Assert.True(mirror.Accepted);
        Assert.Equal(PlatformKind.Twitter, mirror.Platform);
        Assert.Equal(UrlTargetKind.XStatus, mirror.TargetKind);
        Assert.Equal("20", mirror.VideoId);
        Assert.Equal("https://x.com/jack/status/20", mirror.NormalizedUrl);

        ParsedUrlTarget spaces = UrlTargetParser.ParseSingle("https://x.com/i/spaces/1abc23");
        Assert.False(spaces.Accepted);
        Assert.Equal("x_spaces_unsupported", spaces.RejectionCode);

        ParsedUrlTarget profile = UrlTargetParser.ParseSingle("https://twitter.com/OpenAI/media");
        Assert.False(profile.Accepted);
        Assert.Equal("x_profile_unsupported", profile.RejectionCode);

        ParsedUrlTarget tco = UrlTargetParser.ParseSingle("https://t.co/xyz123");
        Assert.False(tco.Accepted);
        Assert.True(tco.NeedsRemoteProbe);
        Assert.Equal("tco_requires_expansion", tco.RejectionCode);
    }

    [Fact]
    public void BatchInput_SplitsLinesAndHandlesSearchPrefix()
    {
        BatchParseResult batch = UrlTargetParser.ParseBatch(
            "https://www.youtube.com/watch?v=WhWc3b3KhnY\r\nytsearch8:fluent design");

        Assert.Equal(2, batch.Targets.Count);
        Assert.Equal(UrlTargetKind.YtVideo, batch.Targets[0].TargetKind);
        Assert.Equal(UrlTargetKind.YtSearch, batch.Targets[1].TargetKind);
        Assert.Equal("fluent design", batch.Targets[1].SearchQuery);
    }
}
