using System.Text.Json;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Storage;
using Xunit;

namespace FluentYTDL.Core.Tests;

/// <summary>Which videos count as downloaded already when a list is read again.</summary>
public sealed class KnownVideosTests
{
    private static ParsedUrlTarget Video(int n) => UrlTargetParser.ParseSingle($"https://www.youtube.com/watch?v=v{n:D10}");

    private static readonly EffectiveIntent Whole = IntentCascade.Collapse(GlobalDefaultsConfig.CreateDefault("C:\\dl"));

    /// <summary>A saved task from when a part of a video could be downloaded.</summary>
    private static readonly string OldClip = JsonSerializer.Serialize(Whole, AppJsonContext.Default.EffectiveIntent)
        .Replace("{\"deliveryMode\"", "{\"clipSection\":{\"state\":\"explicit\",\"startSeconds\":1,\"endSeconds\":2},\"deliveryMode\"", StringComparison.Ordinal);

    private static TaskRecord Row(ParsedUrlTarget video, TaskStatusKind status, EffectiveIntent? intent) => new(
        Guid.NewGuid().ToString("N"), video.OriginalInput, video.NormalizedUrl, "youtube", video.VideoId, "T", null, null, status, null,
        1, null, null, null, null, intent is null ? "{}" : JsonSerializer.Serialize(intent, AppJsonContext.Default.EffectiveIntent), null, null, null, 0, 0, null, []);

    [Fact]
    public async Task OnlyWholeVideosOfTheSameKind_ThatAreThereOrComing_Count()
    {
        using var sandbox = new TestSandbox();
        var db = new SqliteDatabase(sandbox.Paths);
        await db.InitializeAsync();
        ParsedUrlTarget[] videos = [.. Enumerable.Range(0, 450).Select(Video)];
        await db.UpsertTasksBatchAsync(
        [
            Row(videos[0], TaskStatusKind.Completed, Whole),
            Row(videos[1], TaskStatusKind.Queued, Whole),
            Row(videos[2], TaskStatusKind.Failed, Whole),
            Row(videos[3], TaskStatusKind.Cancelled, Whole),
            Row(videos[4], TaskStatusKind.Completed, Whole with { DeliveryMode = DeliveryMode.AudioOnly }),
            Row(videos[5], TaskStatusKind.Completed, Whole) with { EffectiveIntentJson = OldClip },
            Row(videos[6], TaskStatusKind.PostProcessing, Whole),
            Row(videos[7], TaskStatusKind.Completed, null),
            Row(videos[449], TaskStatusKind.Completed, Whole),
        ]);
        var known = new KnownVideos(db);

        Assert.Equal(
            new[] { 0, 1, 6, 7, 449 }.Select(i => videos[i].NormalizedUrl).ToHashSet(),
            (await known.FindAsync(videos, DeliveryMode.VideoWithAudio)).ToHashSet());
        Assert.Equal([videos[4].NormalizedUrl], await known.FindAsync(videos, DeliveryMode.AudioOnly));
    }
}
