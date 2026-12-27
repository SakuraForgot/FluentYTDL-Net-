using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class DownloadCliAndProgressTests
{
    [Fact]
    public void BuildArguments_IsolatesPlatformFlags_NeverEmitsKeepSubsOrLangSort_AndHonorsProxyOff()
    {
        using var sb = new TestSandbox();
        Directory.CreateDirectory(Path.Combine(sb.Paths.ToolsRoot, "deno"));
        File.WriteAllBytes(sb.Paths.ToolsRoot + "\\deno\\deno.exe", "MZ"u8.ToArray());
        CreateSyntheticPotBundle(sb.Paths, "2.0.2");

        var toolchain = new ToolchainManager(sb.Paths);
        AppSettings settings = AppSettings.CreateDefault(Path.Combine(sb.RootDir, "out")) with
        {
            ProxyMode = ProxyModeKind.Off,
            PotEnabled = true,
        };

        string fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "yt_ultrawide_hdr_multiaudio.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(fixturePath));
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "yt:acct");

        ParsedUrlTarget ytTarget = UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY");
        EffectiveIntent intent = IntentCascade.Collapse(settings.DefaultPreset) with
        {
            Subtitles = new SubtitleSelectionAuto(["en", "zh-Hans"], SubtitleSourcePolicy.ManualOnly, null, SubtitleOutputFormat.Srt, Embed: true, KeepExternal: false),
        };
        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, new RuntimeCapabilities(true, false, false, true));

        using StagingTransaction staging = StagingTransaction.Create("t1", intent.OutputDirectory);
        IReadOnlyList<string> dlArgs = DownloadCommandBuilder.BuildDownloadArguments(
            ytTarget,
            plan,
            settings,
            sb.Paths,
            toolchain,
            staging,
            "http://127.0.0.1:4416",
            potReady: true,
            accountSabrOnly: true,
            cookieRunfilePath: Path.Combine(sb.Paths.TempDir, "cookies_run_1.txt"));

        Assert.Contains("--no-plugin-dirs", dlArgs);
        Assert.Contains("--cache-dir", dlArgs);
        Assert.Contains("--plugin-dirs", dlArgs);
        Assert.Contains("--js-runtimes", dlArgs);
        // One argument: yt-dlp forgets an earlier "youtube:" when another one follows.
        string youtube = Assert.Single(dlArgs, a => a.StartsWith("youtube:", StringComparison.Ordinal));
        Assert.Contains("player_client=default,web_safari", youtube);
        Assert.DoesNotContain("missing_pot", youtube);
        Assert.Contains("--write-subs", dlArgs);
        Assert.Contains("--embed-subs", dlArgs);
        Assert.DoesNotContain("--keep-subs", dlArgs);
        Assert.Contains("--progress-template", dlArgs);
        Assert.Contains("--proxy", dlArgs);
        int proxyIdx = dlArgs.ToList().IndexOf("--proxy");
        Assert.Equal(string.Empty, dlArgs[proxyIdx + 1]);

        // X (Twitter) must strip deno/pot/web_safari and rewrite socks5 to socks5h.
        ParsedUrlTarget xTarget = UrlTargetParser.ParseSingle("https://x.com/user/status/1234567890");
        AppSettings xSettings = settings with { ProxyMode = ProxyModeKind.Socks5, ProxyAddress = "127.0.0.1:10808" };
        IReadOnlyList<string> xArgs = DiscoveryCommandBuilder.BuildArguments(
            xTarget,
            xSettings,
            sb.Paths,
            toolchain,
            "http://127.0.0.1:4416",
            potReady: true,
            accountSabrOnly: true,
            cookieRunfilePath: null,
            isPlaylistFlat: false,
            skipPlaylistAuthCheck: false);

        Assert.DoesNotContain("--js-runtimes", xArgs);
        Assert.DoesNotContain("--plugin-dirs", xArgs);
        Assert.DoesNotContain(xArgs, a => a.Contains("web_safari", StringComparison.Ordinal));
        Assert.DoesNotContain(xArgs, a => a.Contains("fetch_pot", StringComparison.Ordinal));
        Assert.Contains("socks5h://127.0.0.1:10808", xArgs);
    }

    [Fact]
    public void TryParseProgressLine_ParsesYtdlpTemplateAndFfmpegClipTime()
    {
        DownloadProgressUpdate? dl = DownloadCommandBuilder.TryParseProgressLine(
            "1: [FluentYTDL]downloading;5242880;10485760;NA;1048576.0;5.2");
        Assert.NotNull(dl);
        Assert.Equal("downloading", dl!.Stage);
        Assert.Equal(0.5, dl.Ratio, 3);
        Assert.Equal(5242880, dl.DownloadedBytes);
        Assert.Equal(10485760, dl.TotalBytes);
        Assert.Equal(5, dl.EtaSeconds);

        DownloadProgressUpdate? clip = DownloadCommandBuilder.TryParseProgressLine(
            "frame=  120 fps= 60 q=23.0 size=  1024kB time=00:00:15.00 bitrate= 559.2kbits/s speed=2.0x",
            expectedClipDurationSeconds: 30.0);
        Assert.NotNull(clip);
        Assert.Equal("clipping", clip!.Stage);
        Assert.Equal(0.5, clip.Ratio, 3);
    }

    [Fact]
    public void TryParseProgressLine_Parses10ColStreamFieldsAndPostProcessLines()
    {
        DownloadProgressUpdate? stream10 = DownloadCommandBuilder.TryParseProgressLine(
            "[FluentYTDL]downloading;2097152;8388608;NA;524288.0;12;vp09.00;none;248;video.f248.webm.part");
        Assert.NotNull(stream10);
        Assert.Equal("downloading", stream10!.Stage);
        Assert.Equal(0.25, stream10.Ratio, 3);
        Assert.Equal("vp09.00", stream10.VCodec);
        Assert.Equal("none", stream10.ACodec);
        Assert.Equal("248", stream10.FormatId);
        Assert.Equal("video.f248.webm.part", stream10.FileName);

        DownloadProgressUpdate? ppStarted = DownloadCommandBuilder.TryParseProgressLine(
            "[FluentYTDL-PP]started;Merger");
        Assert.NotNull(ppStarted);
        Assert.Equal("postprocess", ppStarted!.Stage);
        Assert.Equal("started", ppStarted.PostProcessStatus);
        Assert.Equal(TaskPostProcessKind.Merging, ppStarted.PostProcessKind);

        DownloadProgressUpdate? ppExtract = DownloadCommandBuilder.TryParseProgressLine(
            "[FluentYTDL-PP]started;FFmpegExtractAudio");
        Assert.NotNull(ppExtract);
        Assert.Equal(TaskPostProcessKind.ExtractingAudio, ppExtract!.PostProcessKind);

        DownloadProgressUpdate? legacy6 = DownloadCommandBuilder.TryParseProgressLine(
            "[FluentYTDL]finished;10485760;10485760;NA;NA;0");
        Assert.NotNull(legacy6);
        Assert.Equal("postprocessing", legacy6!.Stage);
        Assert.Equal(1.0, legacy6.Ratio, 3);
        Assert.Null(legacy6.VCodec);
        Assert.Null(legacy6.FormatId);
    }

    [Fact]
    public void StreamDownloadTracker_MapsSplitMultiAudioMuxedAndSubtitleProgressMonotonically()
    {
        const string mediaJson = """
            {
              "id": "DEMO_TRACKER",
              "title": "Tracker Sample",
              "formats": [
                { "format_id": "137", "ext": "mp4", "vcodec": "avc1.640028", "acodec": "none", "width": 1920, "height": 1080, "vbr": 4500 },
                { "format_id": "140-orig", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 128, "language": "en", "language_preference": 10 },
                { "format_id": "140-ja", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 128, "language": "ja", "language_preference": 1 },
                { "format_id": "22", "ext": "mp4", "vcodec": "avc1.64001F", "acodec": "mp4a.40.2", "width": 1280, "height": 720, "tbr": 1500 }
              ]
            }
            """;

        using JsonDocument doc = JsonDocument.Parse(mediaJson);
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "anon");
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        IntentLayer splitLayer = IntentLayer.Empty with
        {
            Video = new VideoSelectionExplicit("137"),
            Audio = new AudioSelectionExplicit(["140-orig", "140-ja"], EnableMultistreams: true),
        };
        EffectiveIntent splitIntent = IntentCascade.Collapse(global, splitLayer);
        ExecutionPlan splitPlan = PlanResolver.ResolvePlan(media, splitIntent, new RuntimeCapabilities(true, true, false, false, PotReady: true));

        var splitTracker = new StreamDownloadTracker(splitPlan, media);
        Assert.Equal(TaskStreamKind.Video, splitTracker.InitialStreamKind);

        // Subtitle progress with leaked video/audio codecs must still classify as Subtitle and cap at 2%.
        StreamProgressSnapshot subSnap = splitTracker.ObserveDownload(
            new DownloadProgressUpdate("postprocessing", 1.0, null, null, 4096, 4096, "avc1.640028", "mp4a.40.2", "137", "video.en.vtt.part"));
        Assert.Equal(TaskStreamKind.Subtitle, subSnap.StreamKind);
        Assert.InRange(subSnap.GlobalRatio, 0.0, 0.02);

        // Video stream covers 0..0.80 smoothly.
        StreamProgressSnapshot vidHalf = splitTracker.ObserveDownload(
            new DownloadProgressUpdate("downloading", 0.5, 1024, 10, 500, 1000, "avc1.640028", "none", "137", "video.f137.mp4.part"));
        Assert.Equal(TaskStreamKind.Video, vidHalf.StreamKind);
        Assert.Equal(0.40, vidHalf.GlobalRatio, 3);

        StreamProgressSnapshot vidDone = splitTracker.ObserveDownload(
            new DownloadProgressUpdate("postprocessing", 1.0, null, null, 1000, 1000, "avc1.640028", "none", "137", "video.f137.mp4"));
        Assert.Equal(TaskStreamKind.Video, vidDone.StreamKind);
        Assert.Equal(0.80, vidDone.GlobalRatio, 3);

        // Multi-audio tracks occupy 0.80..0.88 (1/2) and 0.88..0.96 (2/2).
        StreamProgressSnapshot aud1Done = splitTracker.ObserveDownload(
            new DownloadProgressUpdate("postprocessing", 1.0, null, null, 200, 200, "none", "mp4a.40.2", "140-orig", "video.f140-orig.m4a"));
        Assert.Equal(TaskStreamKind.Audio, aud1Done.StreamKind);
        Assert.Equal(1, aud1Done.StreamIndex);
        Assert.Equal(2, aud1Done.StreamTotal);
        Assert.Equal(0.88, aud1Done.GlobalRatio, 3);

        StreamProgressSnapshot aud2Half = splitTracker.ObserveDownload(
            new DownloadProgressUpdate("downloading", 0.5, 512, 2, 100, 200, "none", "mp4a.40.2", "140-ja", "video.f140-ja.m4a.part"));
        Assert.Equal(TaskStreamKind.Audio, aud2Half.StreamKind);
        Assert.Equal(2, aud2Half.StreamIndex);
        Assert.Equal(2, aud2Half.StreamTotal);
        Assert.Equal(0.92, aud2Half.GlobalRatio, 3);

        double ppRatio = splitTracker.EnterPostProcessStep();
        Assert.True(ppRatio >= 0.97 && ppRatio <= 0.99);

        // Muxed video stream spans 0..0.95 cleanly without split audio.
        IntentLayer muxedLayer = IntentLayer.Empty with { Video = new VideoSelectionExplicit("22") };
        EffectiveIntent muxedIntent = IntentCascade.Collapse(global, muxedLayer);
        ExecutionPlan muxedPlan = PlanResolver.ResolvePlan(media, muxedIntent, new RuntimeCapabilities(true, true, false, false, PotReady: true));

        var muxedTracker = new StreamDownloadTracker(muxedPlan, media);
        Assert.Equal(TaskStreamKind.Muxed, muxedTracker.InitialStreamKind);
        StreamProgressSnapshot muxHalf = muxedTracker.ObserveDownload(
            new DownloadProgressUpdate("downloading", 0.5, 1024, 5, 500, 1000, "avc1.64001F", "mp4a.40.2", "22", "video.f22.mp4.part"));
        Assert.Equal(TaskStreamKind.Muxed, muxHalf.StreamKind);
        Assert.Equal(0.475, muxHalf.GlobalRatio, 3);
    }

    [Fact]
    public void StreamDownloadTracker_DoesNotJumpTo98OnPreDownloadThumbnailAndSubtitleConvertors()
    {
        const long videoBytes = 3_840_000_000;
        const long audioBytes = 60_000_000;
        const string mediaJson = """
            {
              "id": "SNWbvhkPpU0",
              "title": "4K Phone Review",
              "formats": [
                { "format_id": "315", "ext": "webm", "vcodec": "vp9", "acodec": "none", "width": 3840, "height": 2160, "filesize": 3840000000 },
                { "format_id": "140-1", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 128, "filesize": 60000000 }
              ]
            }
            """;

        using JsonDocument doc = JsonDocument.Parse(mediaJson);
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "acct");
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        IntentLayer layer = IntentLayer.Empty with
        {
            Video = new VideoSelectionExplicit("315"),
            Audio = new AudioSelectionExplicit(["140-1"]),
        };
        EffectiveIntent intent = IntentCascade.Collapse(global, layer);
        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, new RuntimeCapabilities(true, false, false, true, PotReady: true));

        var tracker = new StreamDownloadTracker(plan, media);

        // Pre-download ThumbnailsConvertor & SubtitlesConvertor must stay <= 2% and remain auxiliary.
        PostProcessProgressSnapshot thumbStart = tracker.ObservePostProcess(TaskPostProcessKind.ConvertingThumbnail, isFinished: false);
        Assert.True(thumbStart.IsPreDownloadAuxiliary);
        Assert.Equal(TaskStreamKind.Cover, thumbStart.StreamKind);
        Assert.InRange(thumbStart.GlobalRatio, 0.0, 0.02);

        PostProcessProgressSnapshot thumbEnd = tracker.ObservePostProcess(TaskPostProcessKind.ConvertingThumbnail, isFinished: true);
        Assert.True(thumbEnd.IsPreDownloadAuxiliary);
        Assert.Equal(TaskStreamKind.Video, thumbEnd.StreamKind);
        Assert.InRange(thumbEnd.GlobalRatio, 0.0, 0.02);

        PostProcessProgressSnapshot subEnd = tracker.ObservePostProcess(TaskPostProcessKind.ConvertingSubtitles, isFinished: true);
        Assert.True(subEnd.IsPreDownloadAuxiliary);
        Assert.InRange(subEnd.GlobalRatio, 0.0, 0.02);

        // 169 MB / 3.84 GB (~4.4%) must report ~4.1%, NEVER 98%.
        StreamProgressSnapshot earlyVideo = tracker.ObserveDownload(
            new DownloadProgressUpdate("downloading", 169_000_000.0 / videoBytes, 15_500_000, 236, 169_000_000, videoBytes, "vp9", "none", "315", "review.f315.webm.part"));
        Assert.Equal(TaskStreamKind.Video, earlyVideo.StreamKind);
        Assert.InRange(earlyVideo.GlobalRatio, 0.035, 0.05);

        // Video finishes -> byte-weighted ceiling (~94.5%).
        StreamProgressSnapshot videoDone = tracker.ObserveDownload(
            new DownloadProgressUpdate("postprocessing", 1.0, null, null, videoBytes, videoBytes, "vp9", "none", "315", "review.f315.webm"));
        Assert.InRange(videoDone.GlobalRatio, 0.94, 0.95);

        // Audio finishes -> PostProcessCeiling (96%).
        StreamProgressSnapshot audioDone = tracker.ObserveDownload(
            new DownloadProgressUpdate("postprocessing", 1.0, null, null, audioBytes, audioBytes, "none", "mp4a.40.2", "140-1", "review.f140-1.m4a"));
        Assert.Equal(0.96, audioDone.GlobalRatio, 3);
        Assert.True(tracker.IsPrimaryMediaCompleted);

        // Post-download Merger now transitions to PostProcessing in [0.97, 0.99].
        PostProcessProgressSnapshot mergeStart = tracker.ObservePostProcess(TaskPostProcessKind.Merging, isFinished: false);
        Assert.False(mergeStart.IsPreDownloadAuxiliary);
        Assert.Equal(TaskPostProcessKind.Merging, mergeStart.PostProcessKind);
        Assert.InRange(mergeStart.GlobalRatio, 0.97, 0.99);
    }

    [Fact]
    public void BuildArguments_UsesFilenameTemplateOverrideBeforeSettingsDefault()
    {
        using var sb = new TestSandbox();
        var toolchain = new ToolchainManager(sb.Paths);
        AppSettings settings = AppSettings.CreateDefault(Path.Combine(sb.RootDir, "out")) with
        {
            DefaultPreset = GlobalDefaultsConfig.CreateDefault(Path.Combine(sb.RootDir, "out")) with
            {
                FilenameTemplate = "%(title)s.%(ext)s",
            },
        };

        string fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "yt_ultrawide_hdr_multiaudio.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(fixturePath));
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "yt:acct");
        ParsedUrlTarget ytTarget = UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY");
        EffectiveIntent intent = IntentCascade.Collapse(settings.DefaultPreset);
        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, new RuntimeCapabilities(true, false, false, true));

        using StagingTransaction staging = StagingTransaction.Create("t_tpl", intent.OutputDirectory);
        IReadOnlyList<string> dlArgs = DownloadCommandBuilder.BuildDownloadArguments(
            ytTarget,
            plan,
            settings,
            sb.Paths,
            toolchain,
            staging,
            "http://127.0.0.1:4416",
            potReady: false,
            accountSabrOnly: false,
            cookieRunfilePath: null,
            filenameTemplateOverride: "%(uploader)s - %(title)s.%(ext)s");

        int idx = dlArgs.ToList().IndexOf("-o");
        Assert.True(idx >= 0);
        Assert.Equal("%(uploader)s - %(title)s.%(ext)s", dlArgs[idx + 1]);
    }

    [Fact]
    public void StreamDownloadTracker_HoldsSpeedAndEtaAcrossTransientNaTicks_ComputesByteRateFallback_AndExpiresCleanly()
    {
        const long videoBytes = 100_000_000;
        const string mediaJson = """
            {
              "id": "HOLD_DEMO",
              "title": "Telemetry Hold Demo",
              "formats": [
                { "format_id": "137", "ext": "mp4", "vcodec": "avc1.640028", "acodec": "none", "width": 1920, "height": 1080, "filesize": 100000000 },
                { "format_id": "140", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 128, "filesize": 5000000 }
              ]
            }
            """;

        using JsonDocument doc = JsonDocument.Parse(mediaJson);
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "acct");
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        IntentLayer layer = IntentLayer.Empty with
        {
            Video = new VideoSelectionExplicit("137"),
            Audio = new AudioSelectionExplicit(["140"]),
        };
        EffectiveIntent intent = IntentCascade.Collapse(global, layer);
        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, new RuntimeCapabilities(true, false, false, true, PotReady: true));
        var tracker = new StreamDownloadTracker(plan, media);

        long baseTicks = Stopwatch.Frequency * 100;
        long AtSec(double s) => baseTicks + (long)Math.Round(s * Stopwatch.Frequency);

        // 1. Live speed and ETA established.
        StreamProgressSnapshot s1 = tracker.ObserveDownload(
            new DownloadProgressUpdate("downloading", 0.10, 10_000_000, 9, 10_000_000, videoBytes, "avc1.640028", "none", "137", "demo.f137.mp4.part"),
            AtSec(0.0));
        Assert.Equal(10_000_000.0, s1.SpeedBytesPerSec!.Value, 0);
        Assert.Equal(10, s1.EtaSeconds); // (90 MB video + 5 MB audio still to come) / 10 MB/s

        // 2. Transient NA speed/ETA ticks within 8s window must preserve speed & count down ETA smoothly.
        StreamProgressSnapshot s2 = tracker.ObserveDownload(
            new DownloadProgressUpdate("downloading", 0.10, null, null, 10_000_000, videoBytes, "avc1.640028", "none", "137", "demo.f137.mp4.part"),
            AtSec(1.5));
        Assert.NotNull(s2.SpeedBytesPerSec);
        Assert.Equal(10_000_000.0, s2.SpeedBytesPerSec!.Value, 0);
        Assert.Equal(9, s2.EtaSeconds);

        StreamProgressSnapshot s3 = tracker.ObserveDownload(
            new DownloadProgressUpdate("downloading", 0.10, null, null, 10_000_000, videoBytes, "avc1.640028", "none", "137", "demo.f137.mp4.part"),
            AtSec(6.0));
        Assert.NotNull(s3.SpeedBytesPerSec);
        Assert.Equal(4, s3.EtaSeconds);

        // 3. Stalled beyond 8.0s holdover window must clear speed & ETA cleanly rather than lying forever.
        StreamProgressSnapshot s4 = tracker.ObserveDownload(
            new DownloadProgressUpdate("downloading", 0.10, null, null, 10_000_000, videoBytes, "avc1.640028", "none", "137", "demo.f137.mp4.part"),
            AtSec(8.5));
        Assert.Null(s4.SpeedBytesPerSec);
        Assert.Null(s4.EtaSeconds);

        // 4. Even if yt-dlp omits speed & eta completely while downloaded_bytes grows, byte-delta fallback computes speed & ETA.
        StreamProgressSnapshot s5 = tracker.ObserveDownload(
            new DownloadProgressUpdate("downloading", 0.25, null, null, 25_000_000, videoBytes, "avc1.640028", "none", "137", "demo.f137.mp4.part"),
            AtSec(10.0));
        Assert.NotNull(s5.SpeedBytesPerSec);
        Assert.Equal(10_000_000.0, s5.SpeedBytesPerSec!.Value, 0); // +15 MB over 1.5s anchor (reset at 8.5s)
        Assert.NotNull(s5.EtaSeconds);
        Assert.Equal(8, s5.EtaSeconds); // (75 MB remaining video + 5 MB audio) / 10 MB/s = 8s

        // 5. ResetTelemetryTimers clears held EMA/ETA across pause/resume.
        tracker.ResetTelemetryTimers();
        StreamProgressSnapshot s6 = tracker.ObserveDownload(
            new DownloadProgressUpdate("downloading", 0.25, null, null, 25_000_000, videoBytes, "avc1.640028", "none", "137", "demo.f137.mp4.part"),
            AtSec(11.0));
        Assert.Null(s6.SpeedBytesPerSec);
        Assert.Null(s6.EtaSeconds);
    }

    private static StreamDownloadTracker CreateSplitTracker(string videoSize, string audioSize)
    {
        string mediaJson = $$"""
            {
              "id": "SIDE_BY_SIDE",
              "title": "Side by side",
              "formats": [
                { "format_id": "313", "ext": "webm", "vcodec": "vp9", "acodec": "none", "width": 3840, "height": 2160{{videoSize}} },
                { "format_id": "251", "ext": "webm", "vcodec": "none", "acodec": "opus", "abr": 128{{audioSize}} }
              ]
            }
            """;
        using JsonDocument doc = JsonDocument.Parse(mediaJson);
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "acct");
        IntentLayer layer = IntentLayer.Empty with
        {
            Video = new VideoSelectionExplicit("313"),
            Audio = new AudioSelectionExplicit(["251"]),
        };
        EffectiveIntent intent = IntentCascade.Collapse(GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL"), layer);
        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, new RuntimeCapabilities(true, false, false, true, PotReady: true));
        return new StreamDownloadTracker(plan, media);
    }

    private static StreamProgressSnapshot Feed(StreamDownloadTracker tracker, string line, double second)
    {
        DownloadProgressUpdate? update = DownloadCommandBuilder.TryParseProgressLine(line);
        Assert.NotNull(update);
        return tracker.ObserveDownload(update!, Stopwatch.Frequency * 100 + (long)Math.Round(second * Stopwatch.Frequency));
    }

    [Fact]
    public void StreamDownloadTracker_SideBySideStreams_KeepTotalsStable_AndDoNotJumpAhead()
    {
        // SABR writes both files at once: yt-dlp prefixes the lines "1: " / "2: " and they arrive in turns.
        const string Audio = "1: [FluentYTDL]{0};{1};7000000;NA;{2};NA;none;opus;251;v.f251.webm";
        const string Video = "2: [FluentYTDL]{0};{1};400000000;NA;{2};NA;vp9;none;313;v.f313.webm";
        StreamDownloadTracker tracker = CreateSplitTracker(", \"filesize\": 400000000", ", \"filesize\": 7000000");

        // Audio reports first and is far ahead; the task must still be at its real start.
        StreamProgressSnapshot first = Feed(tracker, string.Format(Audio, "downloading", 3_500_000, 1_000_000), 0.0);
        Assert.Equal(407_000_000, first.TotalBytes);
        Assert.InRange(first.GlobalRatio, 0.0, 0.02);

        double lastRatio = first.GlobalRatio;
        long lastDone = first.DownloadedBytes!.Value;
        for (int i = 1; i <= 10; i++)
        {
            foreach (string line in new[]
            {
                string.Format(Video, "downloading", i * 20_000_000, 20_000_000),
                string.Format(Audio, "downloading", 3_500_000 + i * 300_000, 1_000_000),
            })
            {
                StreamProgressSnapshot s = Feed(tracker, line, i);
                Assert.Equal(407_000_000, s.TotalBytes);
                Assert.False(s.TotalBytesIsEstimate);
                Assert.True(s.DownloadedBytes >= lastDone);
                Assert.True(s.GlobalRatio >= lastRatio);
                Assert.Equal(TaskStreamKind.Video, s.StreamKind);
                Assert.Equal(21_000_000, s.SpeedBytesPerSec!.Value, 0);
                lastDone = s.DownloadedBytes!.Value;
                lastRatio = s.GlobalRatio;
            }
        }

        // Audio completes long before the video.
        StreamProgressSnapshot audioDone = Feed(tracker, string.Format(Audio, "finished", 7_000_000, "NA"), 10.2);
        Assert.Equal(407_000_000, audioDone.TotalBytes);
        Assert.Equal(207_000_000, audioDone.DownloadedBytes);
        Assert.InRange(audioDone.GlobalRatio, 0.45, 0.52);
        Assert.False(tracker.IsPrimaryMediaCompleted);
        Assert.Equal(TaskStreamKind.Video, audioDone.StreamKind);
        Assert.Equal(10, audioDone.EtaSeconds!.Value, 1.0);

        TaskStreamProgress video = audioDone.Streams!.Single(x => x.Kind == TaskStreamKind.Video);
        TaskStreamProgress audio = audioDone.Streams!.Single(x => x.Kind == TaskStreamKind.Audio);
        Assert.Equal(0.5, video.Ratio, 3);
        Assert.False(video.IsFinished);
        Assert.True(audio.IsFinished);

        StreamProgressSnapshot videoDone = Feed(tracker, string.Format(Video, "finished", 400_000_000, "NA"), 20.0);
        Assert.True(tracker.IsPrimaryMediaCompleted);
        Assert.Equal(0.96, videoDone.GlobalRatio, 3);
        Assert.Equal(407_000_000, videoDone.DownloadedBytes);
        Assert.Null(videoDone.SpeedBytesPerSec);
        Assert.Null(videoDone.EtaSeconds);
    }

    [Fact]
    public void StreamDownloadTracker_StreamsInTurn_CountFinishedStream_InsteadOfRestartingTotals()
    {
        StreamDownloadTracker tracker = CreateSplitTracker(", \"filesize\": 400000000", ", \"filesize\": 7000000");
        Feed(tracker, "[FluentYTDL]downloading;200000000;400000000;NA;20000000;10;vp9;none;313;v.f313.webm", 0);
        StreamProgressSnapshot videoDone = Feed(tracker, "[FluentYTDL]finished;400000000;400000000;NA;NA;NA;vp9;none;313;v.f313.webm", 10);
        Assert.Equal(407_000_000, videoDone.TotalBytes);
        Assert.Equal(400_000_000, videoDone.DownloadedBytes);
        Assert.False(videoDone.Streams!.Single(x => x.Kind == TaskStreamKind.Audio).IsStarted);

        StreamProgressSnapshot audio = Feed(tracker, "[FluentYTDL]downloading;3500000;7000000;NA;1000000;4;none;opus;251;v.f251.webm", 11);
        Assert.Equal(TaskStreamKind.Audio, audio.StreamKind);
        Assert.Equal(407_000_000, audio.TotalBytes);
        Assert.Equal(403_500_000, audio.DownloadedBytes);
    }

    [Fact]
    public void StreamDownloadTracker_MarksEstimatedTotals_AndPrefersListedExactSize()
    {
        const string Estimating = "[FluentYTDL]downloading;1000000;NA;{0};1000000;NA;vp9;none;313;v.f313.webm";

        // Exact listed sizes: the running estimate must not make the total wobble.
        StreamDownloadTracker exact = CreateSplitTracker(", \"filesize\": 400000000", ", \"filesize\": 7000000");
        foreach (int estimate in new[] { 390_000_000, 420_000_000, 405_000_000 })
        {
            StreamProgressSnapshot s = Feed(exact, string.Format(Estimating, estimate), 0);
            Assert.Equal(407_000_000, s.TotalBytes);
            Assert.False(s.TotalBytesIsEstimate);
        }

        // Nothing listed: only the estimate is known, and the audio size is still missing.
        StreamProgressSnapshot unknown = Feed(CreateSplitTracker("", ""), string.Format(Estimating, 390_000_000), 0);
        Assert.Equal(390_000_000, unknown.TotalBytes);
        Assert.True(unknown.TotalBytesIsEstimate);
    }

    [Fact]
    public void StreamDownloadTracker_FileLeftCompleteByAnEarlierRun_CountsAsDownloaded()
    {
        StreamDownloadTracker tracker = CreateSplitTracker(", \"filesize\": 400000000", ", \"filesize\": 7000000");
        StreamProgressSnapshot s = Feed(tracker, "[FluentYTDL]finished;NA;400000000;NA;NA;NA;vp9;none;313;v.f313.webm", 0);
        Assert.Equal(400_000_000, s.DownloadedBytes);
        Assert.Equal(407_000_000, s.TotalBytes);
    }

    [Fact]
    public void StreamDownloadTracker_LateSubtitle_DoesNotReplaceVideoNumbers()
    {
        StreamDownloadTracker tracker = CreateSplitTracker(", \"filesize\": 400000000", ", \"filesize\": 7000000");
        Feed(tracker, "2: [FluentYTDL]downloading;200000000;400000000;NA;20000000;NA;vp9;none;313;v.f313.webm", 0);
        StreamProgressSnapshot s = Feed(tracker, "3: [FluentYTDL]finished;4096;4096;NA;NA;NA;vp9;none;313;v.en.vtt", 0.5);
        Assert.Equal(TaskStreamKind.Video, s.StreamKind);
        Assert.Equal(200_000_000, s.DownloadedBytes);
        Assert.Equal(407_000_000, s.TotalBytes);
        Assert.False(tracker.IsPrimaryMediaCompleted);
    }

    private static void CreateSyntheticPotBundle(FluentYTDL.Core.Runtime.AppPaths paths, string version)
    {
        string potDir = Path.Combine(paths.ToolsRoot, "pot-provider");
        string serverSrcDir = Path.Combine(potDir, "server", "src");
        string pluginDir = Path.Combine(paths.ToolsRoot, "yt-dlp", "yt-dlp-plugins");
        Directory.CreateDirectory(serverSrcDir);
        Directory.CreateDirectory(pluginDir);

        File.WriteAllText(Path.Combine(serverSrcDir, "main.ts"), "// stub", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(potDir, "server", "package.json"), $$"""{"name":"bgutil-ytdlp-pot-provider","version":"{{version}}"}""", new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(potDir, "manifest.json"),
            $$"""{"schema":2,"implementation":"brainicism","upstream_version":"{{version}}","server_version":"{{version}}","plugin_version":"{{version}}"}""",
            new UTF8Encoding(false));

        string zipPath = Path.Combine(pluginDir, PotBundleManager.PluginArchiveFileName);
        using FileStream fs = File.Create(zipPath);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteZipText(archive, "yt_dlp_plugins/extractor/getpot_bgutil.py", $"__version__ = '{version}'\n");
        WriteZipText(archive, "yt_dlp_plugins/extractor/getpot_bgutil_http.py", "class BgUtilHTTPPTP: pass\n");
        WriteZipText(archive, "yt_dlp_plugins/extractor/getpot_bgutil_script.py", "# script\n");

        static void WriteZipText(ZipArchive z, string entryName, string content)
        {
            ZipArchiveEntry entry = z.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }
}
