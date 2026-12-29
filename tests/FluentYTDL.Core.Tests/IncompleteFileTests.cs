using System.Text;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Processing;
using Xunit;

namespace FluentYTDL.Core.Tests;

/// <summary>Files that stopped halfway, titles MP4 has no room for, and tasks that end while they are being stopped.</summary>
public sealed class IncompleteFileTests
{
    [Theory]
    [InlineData(60.0, "0,59.93,0.03\n1,59.98,0.02", false)]
    [InlineData(60.0, "[matroska,webm @ 0001] File ended prematurely\n0,35.9,0.03\n1,36.0,0.02", true)]
    [InlineData(3600.0, "0,3590.0,N/A\n1,3589.0,0.02", false)]
    [InlineData(3600.0, "0,3400.0,0.03", true)]
    [InlineData(60.0, "", false)]
    [InlineData(null, "0,5.0,0.03", false)]
    public void LastPacketFarBeforeTheStatedEnd_MeansCutOff(double? stated, string lastPackets, bool cutOff) =>
        Assert.Equal(cutOff, DownloadedFileCheck.IsCutOff(stated, DownloadedFileCheck.LastPacketEnd(lastPackets.Split('\n'))));

    [Theory]
    [InlineData(600.0, 599.0, false, null)]
    [InlineData(600.0, 400.0, false, "shorter_than_expected")]
    [InlineData(12.0, 8.0, false, null)]
    [InlineData(null, 400.0, false, null)]
    [InlineData(600.0, 400.0, true, "parts_skipped")]
    public void MissingParts_AreReported(double? expected, double actual, bool skipped, string? warning)
    {
        List<string> warnings = [];
        DownloadedFileCheck.AddWarnings(new DownloadFacts(skipped, expected), actual, warnings);
        Assert.Equal(warning is null ? [] : [warning], warnings);
    }

    [Fact]
    public void DamagedVideo_IsToldBeforeASmallerProblem()
    {
        Assert.Equal("parts_skipped", DownloadedFileCheck.MostImportant(["cover_below_5kb_rejected:900", "parts_skipped", "atl_save_returned_false"]));
        Assert.Equal("shorter_than_expected", DownloadedFileCheck.MostImportant(["cover_not_confirmed", "shorter_than_expected"]));
        Assert.Equal("cover_not_confirmed", DownloadedFileCheck.MostImportant(["cover_not_confirmed", "atl_save_returned_false"]));
    }

    [Fact]
    public void SkippedFragment_IsNoticedInTheOutput()
    {
        Assert.True(DownloadedFileCheck.SkippedParts(["[download] Got error: HTTP Error 404; Skipping fragment 12 ..."]));
        Assert.False(DownloadedFileCheck.SkippedParts(["[download] Got error: timed out. Retrying fragment 12 (1/10)..."]));
    }

    [Fact]
    public void IncompleteFile_HasItsOwnRecoverableDiagnosis()
    {
        var diagnosis = new DiagnosticsEngine(ErrorRuleCatalog.LoadDefault()).Diagnose(0, DownloadedFileCheck.IncompleteMessage, phase: "postprocess");
        Assert.Equal("file_incomplete", diagnosis.Code);
        Assert.Equal(FluentYTDL.Contracts.Diagnostics.DiagnosticSeverityKind.Recoverable, diagnosis.Severity);
    }

    [Fact]
    public void LongMp4Title_IsShortenedCleanly_AndKeptInFull()
    {
        string title = string.Concat(Enumerable.Repeat("很长的标题😀", 20));
        List<string> args = Mp4TagWriter.TagArguments(new Dictionary<MediaTag, string> { [MediaTag.Title] = title, [MediaTag.Artist] = "Short" });

        string shown = args[args.IndexOf("--title") + 1];
        Assert.InRange(Encoding.UTF8.GetByteCount(shown), 240, 255);
        Assert.EndsWith("…", shown, StringComparison.Ordinal);
        Assert.StartsWith(shown[..^1], title, StringComparison.Ordinal);
        Assert.False(char.IsHighSurrogate(shown[^2]));
        Assert.Equal(title, args[args.IndexOf("name=FLUENTYTDL_TITLE") - 1]);
        Assert.Equal("Short", args[args.IndexOf("--artist") + 1]);
        Assert.DoesNotContain("name=FLUENTYTDL_ARTIST", args);
    }

    [Fact]
    public void StoppingATaskThatJustEnded_DoesNothing()
    {
        var record = new TaskRecord("t", "u", "u", "youtube", null, "T", null, null, TaskStatusKind.Downloading, null, 0, null, null, null, null, "{}", null, null, null, 0, 0, null, []);
        var exec = new ActiveTaskExecution(record, new CancellationTokenSource(), holdsConcurrencySlot: false, isResume: false);
        exec.Cts.Dispose();
        exec.Cancel();
    }
}
