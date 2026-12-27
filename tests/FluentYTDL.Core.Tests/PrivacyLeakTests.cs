using System.IO.Compression;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Processing;
using Xunit;

namespace FluentYTDL.Core.Tests;

/// <summary>
/// Guards what leaves the computer: logs, exported reports and tags written into media files must not
/// carry the user's name, folders, address or credentials.
/// </summary>
public sealed class PrivacyLeakTests
{
    [Theory]
    [InlineData(@"open C:\Users\zhang san\Videos\a.mp4", "zhang san")]
    [InlineData(@"open C:\\Users\\zhangsan\\Videos", "zhangsan")]
    [InlineData("cwd 'C:/Users/zhangsan'", "zhangsan")]
    [InlineData("\"C:\\Users\\张三\"", "张三")]
    [InlineData(@"\\?\C:\Users\O'Brien\x", "Brien")]
    [InlineData("https://r1.googlevideo.com/videoplayback?expire=1&ip=203.0.113.7&id=x", "203.0.113.7")]
    [InlineData("https://m.googlevideo.com/api/ip/203.0.113.7/id/x", "203.0.113.7")]
    [InlineData("url%3Fip%3D2001%3Adb8%3A%3A1%26id", "2001%3Adb8")]
    [InlineData("https://r1.googlevideo.com/videoplayback?ip=2001:db8::1&id=x", "2001:db8")]
    [InlineData("signed in as someone.name@example.com", "someone.name")]
    [InlineData("--username bob --password hunter2 --newline", "hunter2")]
    [InlineData("--video-password=\"two words\"", "two words")]
    [InlineData("-u bob -p hunter2", "hunter2")]
    [InlineData("--add-headers \"Authorization: Bearer abc.def\"", "abc.def")]
    public void Redact_RemovesPersonalData(string text, string secret) =>
        Assert.DoesNotContain(secret, SensitiveDataRedactor.Redact(text), StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("https://www.youtube.com/@some.channel/videos")]
    [InlineData(@"C:\Users\Public\Videos\a.mp4")]
    [InlineData("yt-dlp version 2026.12.01 from yt-dlp/yt-dlp [abc] (win_exe)")]
    [InlineData("--paths home:D:\\out --newline")]
    public void Redact_KeepsUsefulText(string text) => Assert.Equal(text, SensitiveDataRedactor.Redact(text));

    [Fact]
    public void RedactArguments_HidesCredentialValues()
    {
        IReadOnlyList<string> args = SensitiveDataRedactor.RedactArguments(["--username", "bob", "--password", "hunter2", "-p", "hunter3", "--newline"]);

        Assert.DoesNotContain("bob", args);
        Assert.DoesNotContain("hunter2", args);
        Assert.DoesNotContain("hunter3", args);
        Assert.Equal("--newline", args[^1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BugBundle_ContainsNoUserNameFoldersOrDiskSerial(bool hasArtifacts)
    {
        using var sb = new TestSandbox();
        const string profile = @"C:\Users\张三";
        const string outputDir = @"E:\张三的赛车视频";
        var obs = new ObservabilityService(sb.Paths);
        obs.Log(TraceLogLevel.Info, "test", $@"saved to {outputDir}\a.mp4 from {sb.RootDir}\tools");
        string logPath = Path.Combine(sb.Paths.LogsDir, "task.ytdlp.log");
        await File.WriteAllTextAsync(logPath, $@"[download] Destination: {outputDir}\a.mp4{Environment.NewLine}{profile}\x");

        AppSettings settings = AppSettings.CreateDefault(profile + @"\Downloads");
        TaskRecord task = MakeTask() with
        {
            EffectiveIntentJson = System.Text.Json.JsonSerializer.Serialize(new { outputDirectory = outputDir, poToken = "secret-token" }),
            ExecutionPlanJson = System.Text.Json.JsonSerializer.Serialize(new { nested = new[] { profile + @"\Videos" } }),
            DiagnosisJson = System.Text.Json.JsonSerializer.Serialize(new { rawTail = $"cannot open \"{profile}\"" }),
            FailureLogPath = logPath,
            Artifacts = !hasArtifacts ? [] : [new ArtifactManifestEntry(1, "t1", ArtifactKind.PrimaryMedia, outputDir + @"\a.mp4", 1, 987654321, 1, 2, true, DateTimeOffset.UtcNow)],
        };

        string zipPath = Path.Combine(sb.RootDir, "bug.zip");
        await BugBundleExporter.ExportAsync(sb.Paths, settings, obs, [], task, zipPath);

        using ZipArchive zip = ZipFile.OpenRead(zipPath);
        Assert.True(zip.Entries.Count >= 5);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            string text = System.Text.RegularExpressions.Regex.Unescape(reader.ReadToEnd().Replace(@"\\", "/", StringComparison.Ordinal).Replace(@"\", "/", StringComparison.Ordinal).Replace("/u", @"\u", StringComparison.Ordinal));
            Assert.False(text.Contains("张三", StringComparison.Ordinal), $"{entry.FullName} contains the user name");
            Assert.False(text.Contains(Path.GetFileName(sb.RootDir), StringComparison.Ordinal), $"{entry.FullName} contains the app folder");
            Assert.False(text.Contains("987654321", StringComparison.Ordinal), $"{entry.FullName} contains the disk serial");
            Assert.False(text.Contains("secret-token", StringComparison.Ordinal), $"{entry.FullName} contains a token");
        }

        using var taskReader = new StreamReader(zip.GetEntry("task.json")!.Open());
        string taskJson = await taskReader.ReadToEndAsync();
        using var _ = System.Text.Json.JsonDocument.Parse(taskJson);
        Assert.Equal(hasArtifacts, taskJson.Contains("a.mp4", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MediaReport_ExportsFileNameWithoutFolder()
    {
        using var sb = new TestSandbox();
        string output = Path.Combine(sb.RootDir, "report.json");
        var report = new MediaInspectionReport(@"E:\private folder\a.mp4", "mp4", 1, 1, null, 0, 0, 0, [], new Dictionary<string, string>(), [], false, DateTimeOffset.UtcNow);

        await MediaInspector.ExportRedactedReportAsync(report, output);

        string json = await File.ReadAllTextAsync(output);
        Assert.DoesNotContain("private folder", json, StringComparison.Ordinal);
        Assert.Contains("a.mp4", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=WhWc3b3KhnY&list=PLprivate&si=track&t=5", "https://www.youtube.com/watch?v=WhWc3b3KhnY")]
    [InlineData("https://www.youtube.com/shorts/WhWc3b3KhnY?si=track", "https://www.youtube.com/shorts/WhWc3b3KhnY")]
    [InlineData("https://x.com/a/status/1?s=20&t=track", "https://x.com/a/status/1")]
    [InlineData("https://x.com/a/status/1", "https://x.com/a/status/1")]
    [InlineData(null, null)]
    public void SourceUrlTag_KeepsOnlyWhatIdentifiesTheVideo(string? url, string? expected) =>
        Assert.Equal(expected, SourceUrlTag.Clean(url));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mp4Padding_IsZeroed_AndNothingElseChanges(bool isoMeta)
    {
        using var sb = new TestSandbox();
        byte[] leak = System.Text.Encoding.Unicode.GetBytes(@"C:\Users\zhangsan");
        byte[] zero = new byte[leak.Length];
        // Media data may contain bytes that look like a box and must never be touched.
        byte[] Build(byte[] padding)
        {
            byte[] meta = [.. isoMeta ? new byte[4] : [], .. Box("hdlr", new byte[8]), .. Box("ilst", Box("free", leak)), .. Box("free", padding)];
            return [.. Box("ftyp", new byte[8]), .. Box("moov", [.. Box("mvhd", leak), .. Box("udta", Box("meta", meta))]), .. Box("skip", padding), .. Box("mdat", Box("free", leak))];
        }

        string path = Path.Combine(sb.RootDir, "a.mp4");
        File.WriteAllBytes(path, Build(leak));

        Mp4PaddingCleaner.Clear(path);

        Assert.Equal(Build(zero), File.ReadAllBytes(path));
    }

    [Fact]
    public void Mp4Padding_DamagedFileIsLeftAlone()
    {
        using var sb = new TestSandbox();
        string path = Path.Combine(sb.RootDir, "a.mp4");
        byte[] damaged = [0, 0, 0xFF, 0xFF, .. "free"u8, 1, 2, 3];
        File.WriteAllBytes(path, damaged);

        Mp4PaddingCleaner.Clear(path);

        Assert.Equal(damaged, File.ReadAllBytes(path));
    }

    private static byte[] Box(string type, byte[] body)
    {
        byte[] size = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(size, (uint)(8 + body.Length));
        return [.. size, .. System.Text.Encoding.ASCII.GetBytes(type), .. body];
    }

    private static TaskRecord MakeTask() => new(
        "t1", "https://www.youtube.com/watch?v=WhWc3b3KhnY", "https://www.youtube.com/watch?v=WhWc3b3KhnY", "youtube",
        "WhWc3b3KhnY", "Title", null, null, TaskStatusKind.Failed, null, 0, null, null, null, null,
        "{}", null, null, null, 0, 0, null, []);
}
