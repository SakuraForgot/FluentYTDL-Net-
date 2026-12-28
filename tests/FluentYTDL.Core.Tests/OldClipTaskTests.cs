using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Storage;

namespace FluentYTDL.Core.Tests;

/// <summary>Tasks saved when a part of a video could be downloaded must never quietly become a download of the whole video.</summary>
public sealed class OldClipTaskTests
{
    private const string ClipIntent = """{"deliveryMode":"video_with_audio","clipSection":{"state":"explicit","startSeconds":1,"endSeconds":2,"mode":"coarse"}}""";

    private static TaskRecord Row(TaskStatusKind status, string intent) => new(
        "old", "https://www.youtube.com/watch?v=WhWc3b3KhnY", "https://www.youtube.com/watch?v=WhWc3b3KhnY", "youtube", "WhWc3b3KhnY", "T",
        null, null, status, null, 0.5, null, null, null, null, intent, null, "{}", null, 0, 0, null, []);

    [Theory]
    [InlineData(TaskStatusKind.Failed, TaskStatusKind.Failed, true)]
    [InlineData(TaskStatusKind.Paused, TaskStatusKind.Failed, false)]
    [InlineData(TaskStatusKind.Interrupted, TaskStatusKind.Failed, false)]
    [InlineData(TaskStatusKind.Completed, TaskStatusKind.Completed, true)]
    public async Task IsRefused_AndSaysWhy(TaskStatusKind before, TaskStatusKind after, bool retry)
    {
        await using RouteRig rig = await RouteRig.CreateAsync();
        string file = Path.Combine(rig.Sandbox.RootDir, "clip.mp4");
        await File.WriteAllTextAsync(file, "x");
        await rig.Db.UpsertTaskAsync(Row(before, ClipIntent));
        await rig.Db.ReplaceTaskArtifactsAsync("old", [new ArtifactManifestEntry(null, "old", ArtifactKind.PrimaryMedia, file, 1, null, null, null, true, DateTimeOffset.UtcNow)]);

        (bool accepted, TaskRecord? updated, _) = retry
            ? await rig.Engine.RetryTaskAsync("old")
            : await rig.Engine.ResumeTaskAsync("old");

        TaskRecord saved = (await rig.Db.GetTaskAsync("old"))!;
        Assert.False(accepted);
        Assert.Equal((after, "clip_not_supported"), (updated!.Status, updated.StatusDetailCode));
        Assert.Equal((after, "clip_not_supported"), (saved.Status, saved.StatusDetailCode));
        Assert.Single(saved.Artifacts);
        Assert.Empty(rig.Runs);
    }

    [Theory]
    [InlineData(ClipIntent, true)]
    [InlineData("""{"clipSection":{"state":"disabled"}}""", false)]
    [InlineData("""{"clipSection":null}""", false)]
    [InlineData("{}", false)]
    [InlineData("[]", false)]
    [InlineData("not json", false)]
    public void OnlyTasksWithAChosenPart_Count(string intent, bool expected) =>
        Assert.Equal(expected, OldClipTask.IsClip(intent));
}
