using System.Buffers.Binary;
using System.Net;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Processing;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class CoverAndMixPlaylistTests
{
    private static byte[] MakeMinimalPng(int width, int height, int totalLength = 6 * 1024)
    {
        byte[] buf = new byte[Math.Max(totalLength, 32)];
        // PNG signature
        buf[0] = 0x89; buf[1] = 0x50; buf[2] = 0x4E; buf[3] = 0x47;
        buf[4] = 0x0D; buf[5] = 0x0A; buf[6] = 0x1A; buf[7] = 0x0A;
        // IHDR length = 13
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(8, 4), 13);
        buf[12] = (byte)'I'; buf[13] = (byte)'H'; buf[14] = (byte)'D'; buf[15] = (byte)'R';
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(16, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(20, 4), (uint)height);
        return buf;
    }

    private static byte[] MakeMinimalJpeg(int width, int height, int totalLength = 6 * 1024)
    {
        byte[] buf = new byte[Math.Max(totalLength, 64)];
        int p = 0;
        buf[p++] = 0xFF; buf[p++] = 0xD8; // SOI
        // APP0 segment (length = 6)
        buf[p++] = 0xFF; buf[p++] = 0xE0;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p, 2), 6);
        p += 6;
        // SOF0 segment (length = 11)
        buf[p++] = 0xFF; buf[p++] = 0xC0;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p, 2), 11);
        buf[p + 2] = 8; // precision
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p + 3, 2), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(p + 5, 2), (ushort)width);
        return buf;
    }

    private static byte[] MakeMinimalWebpVp8(int width, int height, int totalLength = 6 * 1024)
    {
        byte[] buf = new byte[Math.Max(totalLength, 32)];
        "RIFF"u8.CopyTo(buf.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), (uint)(buf.Length - 8));
        "WEBP"u8.CopyTo(buf.AsSpan(8, 4));
        "VP8 "u8.CopyTo(buf.AsSpan(12, 4));
        buf[23] = 0x9D; buf[24] = 0x01; buf[25] = 0x2A;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(26, 2), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(28, 2), (ushort)height);
        return buf;
    }

    private static byte[] MakeMinimalWebpVp8L(int width, int height)
    {
        byte[] buf = new byte[32];
        "RIFF"u8.CopyTo(buf.AsSpan(0, 4));
        "WEBP"u8.CopyTo(buf.AsSpan(8, 4));
        "VP8L"u8.CopyTo(buf.AsSpan(12, 4));
        buf[20] = 0x2F;
        uint packed = ((uint)(width - 1) & 0x3FFF) | (((uint)(height - 1) & 0x3FFF) << 14);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(21, 4), packed);
        return buf;
    }

    private static byte[] MakeMinimalWebpVp8X(int width, int height)
    {
        byte[] buf = new byte[32];
        "RIFF"u8.CopyTo(buf.AsSpan(0, 4));
        "WEBP"u8.CopyTo(buf.AsSpan(8, 4));
        "VP8X"u8.CopyTo(buf.AsSpan(12, 4));
        uint wm1 = (uint)(width - 1);
        uint hm1 = (uint)(height - 1);
        buf[24] = (byte)(wm1 & 0xFF);
        buf[25] = (byte)((wm1 >> 8) & 0xFF);
        buf[26] = (byte)((wm1 >> 16) & 0xFF);
        buf[27] = (byte)(hm1 & 0xFF);
        buf[28] = (byte)((hm1 >> 8) & 0xFF);
        buf[29] = (byte)((hm1 >> 16) & 0xFF);
        return buf;
    }

    [Fact]
    public void TryInspectImageHeader_ParsesPngJpegAndWebpDimensions()
    {
        Assert.True(ThumbnailProber.TryInspectImageHeader(MakeMinimalPng(1920, 1080), out string pngExt, out int pngW, out int pngH));
        Assert.Equal(("png", 1920, 1080), (pngExt, pngW, pngH));

        Assert.True(ThumbnailProber.TryInspectImageHeader(MakeMinimalJpeg(1280, 720), out string jpgExt, out int jpgW, out int jpgH));
        Assert.Equal(("jpg", 1280, 720), (jpgExt, jpgW, jpgH));

        Assert.True(ThumbnailProber.TryInspectImageHeader(MakeMinimalWebpVp8(1280, 720), out string vp8Ext, out int vp8W, out int vp8H));
        Assert.Equal(("webp", 1280, 720), (vp8Ext, vp8W, vp8H));

        Assert.True(ThumbnailProber.TryInspectImageHeader(MakeMinimalWebpVp8L(800, 600), out string vp8lExt, out int vp8lW, out int vp8lH));
        Assert.Equal(("webp", 800, 600), (vp8lExt, vp8lW, vp8lH));

        Assert.True(ThumbnailProber.TryInspectImageHeader(MakeMinimalWebpVp8X(2560, 1440), out string vp8xExt, out int vp8xW, out int vp8xH));
        Assert.Equal(("webp", 2560, 1440), (vp8xExt, vp8xW, vp8xH));
    }

    [Fact]
    public async Task ProbeCandidatesAsync_Filters404AndSmallPlaceholders_AndSortsVerifiedHighestFirst()
    {
        byte[] validJpeg = MakeMinimalJpeg(1280, 720, 8192);
        byte[] tinyPlaceholder = MakeMinimalJpeg(120, 90, 2048);

        using var handler = new StubHttpHandler(url =>
        {
            if (url.Contains("maxresdefault", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (url.Contains("sddefault", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tinyPlaceholder) };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validJpeg) };
        });

        var prober = new ThumbnailProber(customHandler: handler);
        List<ThumbnailCandidate> input =
        [
            new("maxres", "https://i.ytimg.com/vi/abc12345678/maxresdefault.jpg", "jpg", 1280, 720, 0, ThumbnailProbeState.Unprobed, null),
            new("sd", "https://i.ytimg.com/vi/abc12345678/sddefault.jpg", "jpg", 640, 480, -1, ThumbnailProbeState.Unprobed, null),
            new("hq720", "https://i.ytimg.com/vi/abc12345678/hq720.webp", "webp", null, null, -2, ThumbnailProbeState.Unprobed, null),
        ];

        IReadOnlyList<ThumbnailCandidate> probed = await prober.ProbeCandidatesAsync(input);

        Assert.Equal("hq720", probed[0].CandidateId);
        Assert.Equal(ThumbnailProbeState.Available, probed[0].ProbeState);
        Assert.Equal("jpg", probed[0].Ext);
        Assert.Equal(1280, probed[0].Width);
        Assert.Equal(720, probed[0].Height);
        Assert.Equal(8192, probed[0].ContentLengthBytes);

        ThumbnailCandidate sd = probed.Single(c => c.CandidateId == "sd");
        Assert.Equal(ThumbnailProbeState.PlaceholderTooSmall, sd.ProbeState);

        ThumbnailCandidate maxres = probed.Single(c => c.CandidateId == "maxres");
        Assert.Equal(ThumbnailProbeState.NotFound, maxres.ProbeState);
    }

    [Fact]
    public async Task CoverOnlyPlanAndPostProcessor_FallbackCleanlyAndNameOutputByVideoTitle()
    {
        using var sb = new TestSandbox();
        var settings = new SettingsService(sb.Paths);
        var obs = new ObservabilityService(sb.Paths);
        var toolchain = new ToolchainManager(sb.Paths, settings: settings, observability: obs);
        var inspector = new MediaInspector(sb.Paths, toolchain);

        byte[] validJpeg = MakeMinimalJpeg(1280, 720, 7000);
        using var handler = new StubHttpHandler(url =>
            url.Contains("maxresdefault", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validJpeg) });
        using var httpClient = new HttpClient(handler);
        var post = new PostProcessor(sb.Paths, toolchain, inspector, httpClient: httpClient, settings: settings);

        var media = new CanonicalMedia(
            Summary: new MediaSummary("rK5TyISxZ_M", PlatformKind.Youtube, "https://www.youtube.com/watch?v=rK5TyISxZ_M", "RAYE - WHERE IS MY HUSBAND!", "RAYE", null, 198, LiveBroadcastState.NotLive, null, null, null),
            OriginalLanguage: "en",
            VideoStreams: [],
            AudioStreams: [],
            SubtitleTracks: [],
            Thumbnails:
            [
                new("maxres", "https://i.ytimg.com/vi/rK5TyISxZ_M/maxresdefault.jpg", "jpg", 1280, 720, 0, ThumbnailProbeState.Unprobed, null),
                new("sd", "https://i.ytimg.com/vi/rK5TyISxZ_M/sddefault.jpg", "webp", 640, 480, -1, ThumbnailProbeState.Unprobed, null),
            ],
            ChaptersCount: 0,
            SabrRestrictedSuspected: false,
            MaxNominalVideoTier: 0,
            FetchedAtUtc: DateTimeOffset.UtcNow,
            AccountScopeKey: "anon");

        string isolatedOutDir = Path.Combine(sb.Paths.DataRoot, "downloads");
        GlobalDefaultsConfig defaults = GlobalDefaultsConfig.CreateDefault(isolatedOutDir) with
        {
            DeliveryMode = DeliveryMode.CoverOnly,
            Cover = new CoverSelectionAuto(CoverOutputFormat.Original, Embed: false, SaveExternal: true),
        };
        EffectiveIntent intent = IntentCascade.Collapse(defaults);
        RuntimeCapabilities caps = new(false, true, false, false, 4, 3, false);
        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, caps);

        Assert.True(plan.IsExecutable);
        Assert.True(plan.Cover.FetchSelectedCandidateDirectly);
        Assert.Equal("jpg", plan.Container.ResolvedExtension);

        using StagingTransaction staging = StagingTransaction.Create("cov1", defaults.OutputDirectory);
        var meta = new MediaMetadataPayload("RAYE - WHERE IS MY HUSBAND!", "RAYE", null, "RAYE", null, media.Summary.CanonicalUrl, "rK5TyISxZ_M");
        PostProcessOutcome outcome = await post.ExecuteAsync(
            plan,
            staging,
            [],
            meta,
            fallbackThumbnails: media.Thumbnails,
            filenameTemplate: "%(title)s [%(id)s].%(ext)s",
            allowCandidateFallback: true);

        Assert.Empty(outcome.Warnings);
        StagedArtifactCandidate staged = Assert.Single(outcome.FinalCandidates);
        Assert.Equal(".jpg", staged.TargetExtension);
        Assert.Equal("RAYE - WHERE IS MY HUSBAND! [rK5TyISxZ_M].jpg", Path.GetFileName(staged.StagedPath));

        IReadOnlyList<ArtifactManifestEntry> committed = staging.Commit(outcome.FinalCandidates);
        ArtifactManifestEntry art = Assert.Single(committed);
        Assert.Equal("RAYE - WHERE IS MY HUSBAND! [rK5TyISxZ_M].jpg", Path.GetFileName(art.FullPath));
        Assert.True(File.Exists(art.FullPath));
    }

    [Fact]
    public async Task MixRadioUrls_ExpandFullyByDefault_AndBatchEnqueuePersistsInPlaylistOrder()
    {
        ParsedUrlTarget compound = UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=rK5TyISxZ_M&list=RDMMrK5TyISxZ_M&start_radio=1");
        Assert.True(compound.Accepted);
        Assert.Equal(UrlTargetKind.YtVideoInPlaylist, compound.TargetKind);
        Assert.Equal(PlaylistKind.MixRadio, compound.ListKind);
        Assert.Equal("rK5TyISxZ_M", compound.VideoId);
        Assert.Equal("RDMMrK5TyISxZ_M", compound.ListId);

        ParsedUrlTarget directMixPlaylist = UrlTargetParser.ParseSingle("https://www.youtube.com/playlist?list=RDMMrK5TyISxZ_M");
        Assert.True(directMixPlaylist.Accepted);
        Assert.Equal(UrlTargetKind.YtPlaylist, directMixPlaylist.TargetKind);
        Assert.Equal(PlaylistKind.MixRadio, directMixPlaylist.ListKind);
        Assert.Equal("rK5TyISxZ_M", directMixPlaylist.VideoId);
        Assert.Equal("https://www.youtube.com/watch?v=rK5TyISxZ_M&list=RDMMrK5TyISxZ_M&start_radio=1", directMixPlaylist.NormalizedUrl);

        using var sb = new TestSandbox();
        var settingsSvc = new SettingsService(sb.Paths);
        AppSettings settings = settingsSvc.GetSnapshot();
        var toolchain = new ToolchainManager(sb.Paths, settings: settingsSvc);

        // Uncapped by default for both Mix/Radio and Standard playlists.
        IReadOnlyList<string> mixArgs = ExtractionCoordinator.BuildDiscoveryArguments(
            compound,
            settings,
            sb.Paths,
            toolchain,
            "http://127.0.0.1:4416",
            potReady: false,
            accountSabrOnly: false,
            cookieRunfilePath: null,
            isPlaylistFlat: true,
            skipPlaylistAuthCheck: false);
        Assert.DoesNotContain("--playlist-end", mixArgs);

        ParsedUrlTarget stdList = UrlTargetParser.ParseSingle("https://www.youtube.com/playlist?list=PL1234567890");
        IReadOnlyList<string> stdArgs = ExtractionCoordinator.BuildDiscoveryArguments(
            stdList,
            settings,
            sb.Paths,
            toolchain,
            "http://127.0.0.1:4416",
            potReady: false,
            accountSabrOnly: false,
            cookieRunfilePath: null,
            isPlaylistFlat: true,
            skipPlaylistAuthCheck: false);
        Assert.DoesNotContain("--playlist-end", stdArgs);
        // Without it yt-dlp reads the whole list before it reports the first video.
        Assert.Contains("--lazy-playlist", stdArgs);

        // Explicit cap is still honored when requested.
        IReadOnlyList<string> explicitCapArgs = ExtractionCoordinator.BuildDiscoveryArguments(
            compound,
            settings,
            sb.Paths,
            toolchain,
            "http://127.0.0.1:4416",
            potReady: false,
            accountSabrOnly: false,
            cookieRunfilePath: null,
            isPlaylistFlat: true,
            skipPlaylistAuthCheck: false,
            playlistMaxItems: 80);
        Assert.Contains("--playlist-end", explicitCapArgs);
        Assert.Equal("80", explicitCapArgs[explicitCapArgs.ToList().IndexOf("--playlist-end") + 1]);

        // High-volume single-transaction batch enqueue preserves summary metadata & exact order.
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var obs = new ObservabilityService(sb.Paths);
        var diag = new DiagnosticsEngine(ErrorRuleCatalog.LoadDefault());
        var gatekeeper = new NetworkGatekeeper(settingsSvc);
        gatekeeper.TripRateLimitPause(); // Pause worker dispatch so queued items remain inspectable in DB.
        var pot = new PotSupervisor(sb.Paths, toolchain, obs, settingsSvc);
        var auth = new AuthService(sb.Paths, settingsSvc, db, pot);
        var extractor = new ExtractionCoordinator(sb.Paths, settingsSvc, auth, toolchain, pot, diag, obs, gatekeeper);
        var inspector = new MediaInspector(sb.Paths, toolchain);
        var post = new PostProcessor(sb.Paths, toolchain, inspector, settings: settingsSvc);
        await using var engine = new DownloadEngine(sb.Paths, settingsSvc, db, auth, toolchain, pot, extractor, post, diag, obs, gatekeeper);

        EffectiveIntent intent = IntentCascade.Collapse(settings.DefaultPreset);
        List<DownloadEngine.BatchEnqueueSpec> specs = new(250);
        for (int i = 0; i < 250; i++)
        {
            string vid = $"vid_{i:D7}A";
            ParsedUrlTarget t = UrlTargetParser.ParseSingle($"https://www.youtube.com/watch?v={vid}");
            var summary = new MediaSummary(
                MediaId: vid,
                Platform: PlatformKind.Youtube,
                CanonicalUrl: t.NormalizedUrl,
                Title: $"Track #{i + 1}",
                ChannelName: "Radio Artist",
                ChannelId: "UCtest",
                DurationSeconds: 180 + i,
                LiveState: LiveBroadcastState.NotLive,
                PreviewThumbnailUrl: $"https://i.ytimg.com/vi/{vid}/mqdefault.jpg",
                PlaylistIndex: i + 1,
                AvailabilityCode: null);
            specs.Add(new DownloadEngine.BatchEnqueueSpec(t, intent, null, null, summary));
        }

        IReadOnlyList<TaskRecord> queued = await engine.EnqueueBatchAsync(specs);
        Assert.Equal(250, queued.Count);
        Assert.Equal("Track #1", queued[0].Title);
        Assert.Equal("Track #250", queued[249].Title);

        TaskPageResult loaded = await db.QueryTasksPageAsync(limit: 500);
        Assert.Equal(250, loaded.Items.Count);
        Assert.Equal("Track #1", loaded.Items[0].Title);
        Assert.Equal("Track #250", loaded.Items[249].Title);
    }

    [Fact]
    public async Task StreamPlaylistAsync_WhenPersonalizedMixUnrecognized_SuppressesFallbackSingleAndRetriesPublicMix()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        var settings = new SettingsService(sb.Paths);
        settings.Update(s => s with { PotEnabled = false });
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var auth = new AuthService(sb.Paths, settings, db);
        var obs = new ObservabilityService(sb.Paths);
        var toolchain = new ToolchainManager(sb.Paths, settings: settings, observability: obs);
        var pot = new PotSupervisor(sb.Paths, toolchain, obs, settings);
        var diag = new DiagnosticsEngine(ErrorRuleCatalog.LoadDefault());
        var gatekeeper = new NetworkGatekeeper(settings);

        List<string> invokedUrls = [];
        var extractor = new ExtractionCoordinator(sb.Paths, settings, auth, toolchain, pot, diag, obs, gatekeeper)
        {
            ProcessRunnerOverride = (_, args, _, _, onLine, _) =>
            {
                string url = args[^1];
                invokedUrls.Add(url);

                if (url.Contains("list=RDMMrK5TyISxZ_M", StringComparison.Ordinal))
                {
                    string warn = "WARNING: [youtube:tab] Unable to recognize playlist. Downloading just video rK5TyISxZ_M";
                    string bogusSingle = """{"id":"rK5TyISxZ_M","title":"RAYE - WHERE IS MY HUSBAND!"}""";
                    onLine?.Invoke(warn);
                    onLine?.Invoke(bogusSingle);
                    return Task.FromResult(new ProcessRunResult(ExitCode: 0, Cancelled: false, OutputLines: [warn, bogusSingle]));
                }

                string item1 = """{"id":"rK5TyISxZ_M","title":"Track 1","playlist_title":"Mix - RAYE","playlist_uploader":"YouTube","playlist_index":1}""";
                string item2 = """{"id":"AbCdEfGhIjK","title":"Track 2","playlist_title":"Mix - RAYE","playlist_uploader":"YouTube","playlist_index":2}""";
                onLine?.Invoke(item1);
                onLine?.Invoke(item2);
                return Task.FromResult(new ProcessRunResult(ExitCode: 0, Cancelled: false, OutputLines: [item1, item2]));
            },
        };

        ParsedUrlTarget target = UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=rK5TyISxZ_M&list=RDMMrK5TyISxZ_M&start_radio=1");
        List<MediaSummary> discovered = [];
        string? seenTitle = null;
        string? seenUploader = null;

        int total = await extractor.StreamPlaylistAsync(
            target,
            s =>
            {
                discovered.Add(s);
                return Task.CompletedTask;
            },
            onPlaylistMeta: (t, u) =>
            {
                seenTitle ??= t;
                seenUploader ??= u;
            });

        Assert.Equal(2, invokedUrls.Count);
        Assert.Contains("list=RDMMrK5TyISxZ_M", invokedUrls[0], StringComparison.Ordinal);
        Assert.Contains("list=RDrK5TyISxZ_M", invokedUrls[1], StringComparison.Ordinal);
        Assert.Equal(2, total);
        Assert.Equal(2, discovered.Count);
        Assert.Equal("Mix - RAYE", seenTitle);
        Assert.Equal("YouTube", seenUploader);
    }

    private sealed class StubHttpHandler(Func<string, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request.RequestUri?.AbsoluteUri ?? string.Empty));
    }
}
