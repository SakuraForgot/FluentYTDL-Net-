using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Storage;

namespace FluentYTDL.Core.Tests;

public sealed class SqliteStorageTests
{
    private static TaskRecord MakeTask(string id, TaskStatusKind status, long updatedAtMs, string title = "Sample Video") => new(
        Id: id,
        Url: $"https://www.youtube.com/watch?v={id}",
        NormalizedUrl: $"https://www.youtube.com/watch?v={id}",
        Platform: "youtube",
        VideoId: id,
        Title: title,
        ChannelName: "Channel",
        DurationSeconds: 120,
        Status: status,
        StatusDetailCode: null,
        ProgressRatio: 0.42,
        SpeedBytesPerSec: 1024 * 500,
        EtaSeconds: 15,
        DownloadedBytes: 5000,
        TotalBytes: 12000,
        EffectiveIntentJson: "{}",
        ExecutionPlanJson: null,
        DiagnosisJson: null,
        FailureLogPath: null,
        CreatedAtMs: updatedAtMs - 100,
        UpdatedAtMs: updatedAtMs,
        CompletedAtMs: null,
        Artifacts: []);

    [Fact]
    public async Task RecoverInterruptedTasks_TransitionsActiveStagesWithExactCodes()
    {
        using var sb = new TestSandbox();
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();

        await db.UpsertTaskAsync(MakeTask("t1", TaskStatusKind.Extracting, 1000));
        await db.UpsertTaskAsync(MakeTask("t2", TaskStatusKind.Downloading, 2000));
        await db.UpsertTaskAsync(MakeTask("t3", TaskStatusKind.PostProcessing, 3000));
        await db.UpsertTaskAsync(MakeTask("t4", TaskStatusKind.Completed, 4000));

        int recovered = await db.RecoverInterruptedTasksAsync();
        Assert.Equal(3, recovered);

        Assert.Equal("interrupted_during_extract", (await db.GetTaskAsync("t1"))!.StatusDetailCode);
        Assert.Equal("interrupted_during_download", (await db.GetTaskAsync("t2"))!.StatusDetailCode);
        Assert.Equal("interrupted_during_postprocess", (await db.GetTaskAsync("t3"))!.StatusDetailCode);
        Assert.Equal(TaskStatusKind.Interrupted, (await db.GetTaskAsync("t2"))!.Status);
        Assert.Equal(TaskStatusKind.Completed, (await db.GetTaskAsync("t4"))!.Status);
    }

    [Fact]
    public async Task KeysetPagination_AndScopedArtifactDeletion_OnlyDeleteRecordedFiles()
    {
        using var sb = new TestSandbox();
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();

        string mediaDir = Path.Combine(sb.RootDir, "media");
        Directory.CreateDirectory(mediaDir);
        string ownedFile = Path.Combine(mediaDir, "owned.mp4");
        string siblingFile = Path.Combine(mediaDir, "keep_me.mp4");
        await File.WriteAllTextAsync(ownedFile, "video");
        await File.WriteAllTextAsync(siblingFile, "other");

        TaskRecord t1 = MakeTask("t1", TaskStatusKind.Completed, 1000) with
        {
            Artifacts = [new ArtifactManifestEntry(null, "t1", ArtifactKind.PrimaryMedia, ownedFile, 5, 1, 2, 3, true, DateTimeOffset.UtcNow)]
        };
        await db.UpsertTaskAsync(t1);
        await db.UpsertTaskAsync(MakeTask("t2", TaskStatusKind.Queued, 2000));
        await db.UpsertTaskAsync(MakeTask("t3", TaskStatusKind.Failed, 3000));

        TaskPageResult page1 = await db.QueryTasksPageAsync(limit: 2);
        Assert.Equal(2, page1.Items.Count);
        Assert.True(page1.HasMore);
        Assert.Equal("t3", page1.Items[0].Id);
        Assert.Equal("t2", page1.Items[1].Id);

        TaskPageResult page2 = await db.QueryTasksPageAsync(limit: 2, cursorUpdatedAtMs: page1.NextCursorUpdatedAtMs, cursorId: page1.NextCursorId);
        Assert.Single(page2.Items);
        Assert.Equal("t1", page2.Items[0].Id);
        Assert.False(page2.HasMore);

        (bool removed, int deletedFiles, _) = await db.RemoveTaskAsync("t1", deleteRecordedArtifacts: true);
        Assert.True(removed);
        Assert.Equal(1, deletedFiles);
        Assert.False(File.Exists(ownedFile));
        Assert.True(File.Exists(siblingFile));
    }

    [Fact]
    public async Task Notifications_CanBeDeletedOneByOneOrAllAtOnce()
    {
        using var sb = new TestSandbox();
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var store = new NotificationStore(db);
        long first = await store.AddAsync("info", "a");
        long second = await store.AddAsync("info", "b");
        await store.AddAsync("info", "c");

        await store.DeleteAsync(second);
        Assert.Equal(["c", "a"], (await store.ListAsync()).Select(n => n.MessageCode));

        await store.DeleteAsync(null);
        Assert.Empty(await store.ListAsync());
        Assert.True(await store.AddAsync("info", "d") > first);
    }

    [Fact]
    public async Task Notifications_AndAccountProfiles_RoundTripCorrectly()
    {
        using var sb = new TestSandbox();
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();

        await new NotificationStore(db).AddAsync("warning", "rate_limited_429", new Dictionary<string, string> { ["task"] = "v1" });
        IReadOnlyList<NotificationRecord> notes = await new NotificationStore(db).ListAsync();
        Assert.Single(notes);
        Assert.False(notes[0].IsRead);
        Assert.Equal("v1", notes[0].Parameters["task"]);

        await new NotificationStore(db).MarkAllReadAsync();
        Assert.True((await new NotificationStore(db).ListAsync())[0].IsRead);

        await db.UpsertAccountProfileAsync(new AccountProfileRecord(
            "yt_main", AccountPlatformKind.YouTube, "Main", "yt_main.dpapi", SabrOnly: true, IsActive: true,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        IReadOnlyList<AccountProfileRecord> profiles = await db.ListAccountProfilesAsync(AccountPlatformKind.YouTube);
        Assert.Single(profiles);
        Assert.True(profiles[0].SabrOnly);
        Assert.True(profiles[0].IsActive);
    }
}
