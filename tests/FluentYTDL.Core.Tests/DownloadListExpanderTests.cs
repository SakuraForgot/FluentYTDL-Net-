using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Routing;

namespace FluentYTDL.Core.Tests;

public sealed class DownloadListExpanderTests
{
    private const string ListA = "https://www.youtube.com/playlist?list=PLaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string ListB = "https://www.youtube.com/playlist?list=PLbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Video = "https://www.youtube.com/watch?v=zzzzzzzzzzz";

    private static string Id(int n, char prefix = 'v') => $"{prefix}{n:D10}";

    private static MediaSummary Entry(string id) => new(
        id, PlatformKind.Youtube, $"https://www.youtube.com/watch?v={id}", $"Title {id}",
        null, null, null, LiveBroadcastState.NotLive, null, null, null);

    private static DownloadListExpander.ListReader Reader(int count, Action<int>? onRead = null) =>
        async (target, maxEntries, onEntry, ct) =>
        {
            char prefix = target.ListId!.Contains('b') ? 'b' : 'v';
            for (int i = 1; i <= Math.Min(count, maxEntries); i++)
            {
                ct.ThrowIfCancellationRequested();
                onRead?.Invoke(i);
                await onEntry(Entry(Id(i, prefix)));
            }
        };

    private static Task<ExpandForDownloadResponse> Expand(
        BlindPlaylistExpandPolicy policy,
        DownloadListExpander.ListReader reader,
        bool forPicking = false,
        params string[] urls) =>
        DownloadListExpander.ExpandAsync(
            new ExpandForDownloadRequest([.. urls.Select(UrlTargetParser.ParseSingle)], forPicking),
            new BlindPlaylistExpandSettings(policy, 50, 500),
            reader);

    [Theory]
    [InlineData(20, ListExpandDecision.Enqueue)]
    [InlineData(50, ListExpandDecision.Enqueue)]
    [InlineData(51, ListExpandDecision.Confirm)]
    public async Task Threshold_DecidesBetweenQueueingAndAsking_WithOneItemPerVideo(int count, ListExpandDecision expected)
    {
        ExpandForDownloadResponse res = await Expand(BlindPlaylistExpandPolicy.AutoWithinThreshold, Reader(count), urls: ListA);

        Assert.Equal(expected, res.Decision);
        Assert.False(res.Truncated);
        Assert.Equal(Enumerable.Range(1, count).Select(i => Id(i)), res.Items.Select(i => i.Target.VideoId!));
        Assert.All(res.Items, i => Assert.Equal($"Title {i.Target.VideoId}", i.Summary!.Title));
    }

    [Fact]
    public async Task KnownVideosOfAList_AreSkipped_ButNotASingleLink()
    {
        DownloadListExpander.KnownVideoFinder known = (videos, _) => Task.FromResult<IReadOnlySet<string>>(
            videos.Take(10).Select(v => v.NormalizedUrl).Append(UrlTargetParser.ParseSingle(Video).NormalizedUrl).ToHashSet());

        ExpandForDownloadResponse res = await DownloadListExpander.ExpandAsync(
            new ExpandForDownloadRequest([UrlTargetParser.ParseSingle(Video), UrlTargetParser.ParseSingle(ListA)]),
            new BlindPlaylistExpandSettings(BlindPlaylistExpandPolicy.AutoWithinThreshold, 50, 500),
            Reader(55),
            known);

        // 45 new ones stay below the limit for asking.
        Assert.Equal(ListExpandDecision.Enqueue, res.Decision);
        Assert.Equal(10, res.SkippedCount);
        Assert.Equal(["zzzzzzzzzzz", .. Enumerable.Range(11, 45).Select(i => Id(i))], res.Items.Select(i => i.Target.VideoId!));
    }

    [Fact]
    public async Task EnqueueAll_IgnoresThreshold_ButNeverReadsPastTheHardLimit()
    {
        int read = 0;
        ExpandForDownloadResponse res = await Expand(
            BlindPlaylistExpandPolicy.AlwaysEnqueueAll, Reader(5000, n => read = n), urls: ListA);

        Assert.Equal(ListExpandDecision.Enqueue, res.Decision);
        Assert.Equal(500, res.Items.Count);
        Assert.True(res.Truncated);
        Assert.Equal(501, read);
    }

    [Fact]
    public async Task ExactlyTheHardLimit_IsNotReportedAsTruncated()
    {
        ExpandForDownloadResponse res = await Expand(BlindPlaylistExpandPolicy.AlwaysEnqueueAll, Reader(500), urls: ListA);

        Assert.Equal(500, res.Items.Count);
        Assert.False(res.Truncated);
    }

    [Fact]
    public async Task InspectPolicy_OpensASingleListWithoutReadingItFirst()
    {
        bool read = false;
        ExpandForDownloadResponse res = await Expand(
            BlindPlaylistExpandPolicy.AlwaysInspectList, Reader(3, _ => read = true), urls: ListA);

        Assert.Equal(ListExpandDecision.Pick, res.Decision);
        Assert.Empty(res.Items);
        Assert.False(read);
    }

    [Fact]
    public async Task VideoLinks_IncludingAVideoInsideAPlaylist_NeverExpand()
    {
        ExpandForDownloadResponse res = await Expand(
            BlindPlaylistExpandPolicy.AlwaysInspectList,
            (_, _, _, _) => throw new InvalidOperationException("must not read a list"),
            urls: [Video, "https://www.youtube.com/watch?v=yyyyyyyyyyy&list=PLaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"]);

        Assert.Equal(ListExpandDecision.Enqueue, res.Decision);
        Assert.Equal(["zzzzzzzzzzz", "yyyyyyyyyyy"], res.Items.Select(i => i.Target.VideoId!));
    }

    [Fact]
    public async Task MixedLinks_ExpandInPlace_AndTheThresholdCountsAllListsTogether()
    {
        ExpandForDownloadResponse small = await Expand(
            BlindPlaylistExpandPolicy.AutoWithinThreshold, Reader(2), urls: [ListA, Video, ListB]);
        Assert.Equal(ListExpandDecision.Enqueue, small.Decision);
        Assert.Equal([Id(1), Id(2), "zzzzzzzzzzz", Id(1, 'b'), Id(2, 'b')], small.Items.Select(i => i.Target.VideoId!));

        ExpandForDownloadResponse large = await Expand(
            BlindPlaylistExpandPolicy.AutoWithinThreshold, Reader(30), urls: [ListA, ListB]);
        Assert.Equal(ListExpandDecision.Confirm, large.Decision);
        Assert.Equal(60, large.Items.Count);
    }

    [Fact]
    public async Task ForPicking_ExpandsEveryList_WhateverThePolicy()
    {
        ExpandForDownloadResponse res = await Expand(
            BlindPlaylistExpandPolicy.AlwaysEnqueueAll, Reader(2), forPicking: true, urls: [ListA, Video]);

        Assert.Equal(ListExpandDecision.Pick, res.Decision);
        Assert.Equal(3, res.Items.Count);
    }

    [Fact]
    public async Task RepeatedVideosAndNestedLists_AreLeftOut()
    {
        ExpandForDownloadResponse res = await Expand(
            BlindPlaylistExpandPolicy.AutoWithinThreshold,
            async (_, _, onEntry, _) =>
            {
                await onEntry(Entry(Id(1)));
                await onEntry(Entry(Id(1)));
                await onEntry(Entry("nested") with { CanonicalUrl = ListB });
                await onEntry(Entry(Id(2)));
            },
            urls: ListA);

        Assert.Equal([Id(1), Id(2)], res.Items.Select(i => i.Target.VideoId!));
    }

    [Fact]
    public async Task CallerCancellation_IsPassedOn()
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DownloadListExpander.ExpandAsync(
            new ExpandForDownloadRequest([UrlTargetParser.ParseSingle(ListA)]),
            new BlindPlaylistExpandSettings(BlindPlaylistExpandPolicy.AutoWithinThreshold, 50, 500),
            Reader(20, n => { if (n == 3) { cts.Cancel(); } }),
            ct: cts.Token));
    }
}
