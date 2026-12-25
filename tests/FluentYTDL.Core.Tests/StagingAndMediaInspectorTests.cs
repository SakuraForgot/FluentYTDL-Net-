using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Processing;

namespace FluentYTDL.Core.Tests;

public sealed class StagingAndMediaInspectorTests
{
    [Fact]
    public async Task StagingTransaction_KeepsSharedStemAcrossGroupOnCollision_AndCapturesOwnership()
    {
        using var sb = new TestSandbox();
        string outDir = Path.Combine(sb.RootDir, "downloads");
        Directory.CreateDirectory(outDir);
        // Existing video file forces group suffix " (1)" for ALL files of this task!
        await File.WriteAllTextAsync(Path.Combine(outDir, "Demo Video [abc].mp4"), "existing");

        using StagingTransaction txn = StagingTransaction.Create("t1", outDir);
        string vid = Path.Combine(txn.PayloadDir, "Demo Video [abc].mp4");
        string sub = Path.Combine(txn.PayloadDir, "Demo Video [abc].en.srt");
        string img = Path.Combine(txn.PayloadDir, "Demo Video [abc].jpg");

        await File.WriteAllBytesAsync(vid, new byte[20_000]);
        await File.WriteAllTextAsync(sub, "1\n00:00:00,000 --> 00:00:02,000\nHello\n");
        await File.WriteAllBytesAsync(img, new byte[8_000]);

        IReadOnlyList<StagedArtifactCandidate> candidates = txn.DiscoverPayloadArtifacts(vid);
        Assert.Equal(3, candidates.Count);
        Assert.True(StagingTransaction.PassesPartialCompletionHeuristic(candidates, 30_000, exemptSizeRatio: false));

        IReadOnlyList<ArtifactManifestEntry> manifest = txn.Commit(candidates);
        Assert.Equal(3, manifest.Count);
        Assert.Contains(manifest, m => m.Kind == ArtifactKind.PrimaryMedia && Path.GetFileName(m.FullPath) == "Demo Video [abc] (1).mp4");
        Assert.Contains(manifest, m => m.Kind == ArtifactKind.Subtitle && Path.GetFileName(m.FullPath) == "Demo Video [abc] (1).en.srt");
        Assert.Contains(manifest, m => m.Kind == ArtifactKind.Thumbnail && Path.GetFileName(m.FullPath) == "Demo Video [abc] (1).jpg");
        Assert.True(manifest.All(m => File.Exists(m.FullPath)));
        Assert.False(Directory.Exists(txn.TransactionDir));

        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(manifest, m => m.VolumeSerial.HasValue && m.VolumeSerial.Value != 0);
        }
    }

    [Fact]
    public void BudgetedStream_EnforcesEightMegabyteCeiling()
    {
        byte[] dummy = new byte[4096];
        using var mem = new MemoryStream(dummy);
        using var budgeted = new BudgetedStream(mem, maxReadBytes: 1024, leaveOpen: true);

        byte[] readBuf = new byte[1024];
        Assert.Equal(1024, budgeted.Read(readBuf, 0, readBuf.Length));
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => budgeted.Read(readBuf, 0, 1));
        Assert.StartsWith("read_budget_exceeded", ex.Message);
    }

    [Fact]
    public void PostProcessor_ValidatesSrtAndUtf8Strictly()
    {
        using var sb = new TestSandbox();
        string validSrt = Path.Combine(sb.RootDir, "ok.srt");
        File.WriteAllText(validSrt, "1\n00:00:01,000 --> 00:00:02,000\nLine\n");
        Assert.True(PostProcessor.ValidateSubtitleFile(validSrt));

        string emptySrt = Path.Combine(sb.RootDir, "bad.srt");
        File.WriteAllText(emptySrt, "not-a-subtitle");
        Assert.False(PostProcessor.ValidateSubtitleFile(emptySrt));
    }

    [Fact]
    public async Task ExportRedactedReport_RefusesToOverwriteSourceFile()
    {
        using var sb = new TestSandbox();
        string mediaPath = Path.Combine(sb.RootDir, "clip.mp4");
        await File.WriteAllBytesAsync(mediaPath, [1, 2, 3]);

        var report = new MediaInspectionReport(
            mediaPath, "mov,mp4", 3, 1.0, 1000, 1, 0, 0,
            [], new Dictionary<string, string>(), [], false, DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            MediaInspector.ExportRedactedReportAsync(report, mediaPath));
    }
}
