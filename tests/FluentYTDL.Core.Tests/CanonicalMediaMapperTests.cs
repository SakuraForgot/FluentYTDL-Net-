using System.Text.Json;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Core.Media;

namespace FluentYTDL.Core.Tests;

public sealed class CanonicalMediaMapperTests
{
    private static JsonElement LoadFixture(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
        string text = File.ReadAllText(path);
        using JsonDocument doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    [Fact]
    public void UltrawideAndVerticalResolutions_MapToAccurateNominalTiers()
    {
        JsonElement ultrawideJson = LoadFixture("yt_ultrawide_hdr_multiaudio.json");
        CanonicalMedia ultrawide = CanonicalMediaMapper.MapCanonicalMedia(ultrawideJson, "yt:acc1");

        // Storyboard must be dropped
        Assert.DoesNotContain(ultrawide.VideoStreams, v => v.FormatId == "sb0");

        VideoStreamFact v1080 = ultrawide.VideoStreams.Single(v => v.FormatId == "137");
        Assert.Equal(800, v1080.ShortEdge);
        Assert.Equal(1080, v1080.EffectiveShortEdge);
        Assert.Equal(1080, v1080.NominalTier);
        Assert.Equal(FileSizeKind.Exact, v1080.SizeKind);
        Assert.Equal(DynamicRangeKind.Sdr, v1080.DynamicRange);

        VideoStreamFact v4k = ultrawide.VideoStreams.Single(v => v.FormatId == "313");
        Assert.Equal(1608, v4k.ShortEdge);
        Assert.Equal(2160, v4k.NominalTier);
        Assert.Equal(FileSizeKind.Estimated, v4k.SizeKind);
        Assert.Equal(DynamicRangeKind.Hdr10, v4k.DynamicRange);

        VideoStreamFact v2kUnknownSize = ultrawide.VideoStreams.Single(v => v.FormatId == "399-2k");
        Assert.Equal(1080, v2kUnknownSize.NominalTier);
        Assert.Equal(FileSizeKind.Unknown, v2kUnknownSize.SizeKind);

        Assert.Equal(2160, ultrawide.MaxNominalVideoTier);

        JsonElement shortsJson = LoadFixture("yt_shorts_portrait_1080.json");
        CanonicalMedia shorts = CanonicalMediaMapper.MapCanonicalMedia(shortsJson, "yt:anon");
        VideoStreamFact vert1080 = shorts.VideoStreams.Single(v => v.FormatId == "137-vert");
        Assert.Equal(1080, vert1080.ShortEdge);
        Assert.Equal(1080, vert1080.NominalTier);
        // Missing dynamic_range must remain Unknown, never coerced to SDR
        Assert.Equal(DynamicRangeKind.Unknown, vert1080.DynamicRange);
    }

    [Fact]
    public void SubtitlesAndAudioRoles_RetainDistinctIdsAndAllRepresentations()
    {
        JsonElement json = LoadFixture("yt_ultrawide_hdr_multiaudio.json");
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(json, "yt:acc1");

        // Same language manual vs ASR get distinct TrackIds
        SubtitleTrackFact manualEn = media.SubtitleTracks.Single(t => t.TrackId == "manual:en-GB");
        SubtitleTrackFact asrEn = media.SubtitleTracks.Single(t => t.TrackId == "asr:en-GB");
        Assert.Equal(SubtitleSourceKind.Manual, manualEn.SourceKind);
        Assert.Equal(SubtitleSourceKind.Asr, asrEn.SourceKind);
        Assert.Equal(3, manualEn.Representations.Count);

        SubtitleTrackFact zhHansTrans = media.SubtitleTracks.Single(t => t.ExtractorLangKey == "zh-Hans-ja");
        Assert.Equal(SubtitleSourceKind.AutoTranslated, zhHansTrans.SourceKind);
        Assert.Equal("zh-Hans", zhHansTrans.TargetLanguage);
        Assert.Equal("ja", zhHansTrans.SourceLanguage);

        Assert.Equal(AudioTrackRole.Original, media.AudioStreams.Single(a => a.FormatId == "251-orig-ja").Role);
        Assert.Equal(AudioTrackRole.Default, media.AudioStreams.Single(a => a.FormatId == "140-def-en").Role);
        Assert.Equal(AudioTrackRole.Dub, media.AudioStreams.Single(a => a.FormatId == "251-dub-zh").Role);
        Assert.Equal(AudioTrackRole.Descriptive, media.AudioStreams.Single(a => a.FormatId == "233").Role);

        // Prefers webpage_url over HLS URL trap
        Assert.Equal("https://www.youtube.com/watch?v=DEMO_ULTRAWIDE_4K", media.Summary.CanonicalUrl);
    }

    [Fact]
    public void PlaylistFlatEntry_IgnoresHlsUrlTrapAndUnknownDynamicRangeIsPreserved()
    {
        JsonElement entry = LoadFixture("yt_playlist_flat_entry.json");
        MediaSummary summary = CanonicalMediaMapper.MapSummary(entry);
        Assert.Equal("https://www.youtube.com/watch?v=DEMO_PLAYLIST_ITEM_3", summary.CanonicalUrl);
        Assert.Equal(3, summary.PlaylistIndex);

        JsonElement sabr = LoadFixture("yt_sabr_restricted_720p.json");
        CanonicalMedia sabrMedia = CanonicalMediaMapper.MapCanonicalMedia(sabr, "yt:anon", sabrDetectedInStderr: true);
        VideoStreamFact futureHdr = sabrMedia.VideoStreams.Single(v => v.FormatId == "18");
        Assert.Equal(DynamicRangeKind.Unknown, futureHdr.DynamicRange);
        Assert.Equal("CUSTOM_FUTURE_HDR", futureHdr.RawDynamicRange);
        Assert.True(sabrMedia.SabrRestrictedSuspected);
    }

    [Fact]
    public void DrmAndFormatNoteTokens_DropOnlyDrmTrue_AndIgnorePreferenceMinus10FalsePositive()
    {
        const string json = """
            {
              "id": "DEMO_GUEST_FACTS",
              "title": "Post-live and DRM edge cases",
              "formats": [
                {
                  "format_id": "drm-true",
                  "ext": "mp4",
                  "vcodec": "avc1.640028",
                  "acodec": "none",
                  "width": 1920,
                  "height": 1080,
                  "has_drm": true
                },
                {
                  "format_id": "drm-maybe-1080",
                  "ext": "mp4",
                  "vcodec": "avc1.640028",
                  "acodec": "none",
                  "width": 1920,
                  "height": 1080,
                  "has_drm": "maybe",
                  "protocol": "m3u8_native"
                },
                {
                  "format_id": "postlive-720",
                  "ext": "mp4",
                  "vcodec": "avc1.4d401f",
                  "acodec": "mp4a.40.2",
                  "width": 1280,
                  "height": 720,
                  "preference": -10,
                  "format_note": "720p, only last 2 hours",
                  "has_drm": "no"
                },
                {
                  "format_id": "damaged-1080",
                  "ext": "mp4",
                  "vcodec": "avc1.640028",
                  "acodec": "none",
                  "width": 1920,
                  "height": 1080,
                  "format_note": "1080p, DAMAGED"
                },
                {
                  "format_id": "pot-missing-1080",
                  "ext": "mp4",
                  "vcodec": "vp9",
                  "acodec": "none",
                  "width": 1920,
                  "height": 1080,
                  "format_note": "1080p MISSING POT",
                  "protocol": "https"
                },
                {
                  "format_id": "140-broken",
                  "ext": "m4a",
                  "vcodec": "none",
                  "acodec": "mp4a.40.2",
                  "abr": 128,
                  "format_note": "medium, broken"
                },
                {
                  "format_id": "251-missing-pot",
                  "ext": "webm",
                  "vcodec": "none",
                  "acodec": "opus",
                  "abr": 160,
                  "format_note": "Original, MISSING POT"
                }
              ]
            }
            """;

        using JsonDocument doc = JsonDocument.Parse(json);
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "anon", resolvedAsGuest: true);

        Assert.True(media.ResolvedAsGuest);
        Assert.True(media.HasMissingPotStreams);

        // Only has_drm === true is dropped; has_drm === "maybe" and "no" remain.
        Assert.DoesNotContain(media.VideoStreams, v => v.FormatId == "drm-true");
        VideoStreamFact maybeDrm = media.VideoStreams.Single(v => v.FormatId == "drm-maybe-1080");
        Assert.True(maybeDrm.HasMaybeDrm);
        Assert.False(maybeDrm.IsDamagedOrBroken);

        // preference == -10 ("only last 2 hours") must NOT be misclassified as damaged.
        VideoStreamFact postLive = media.VideoStreams.Single(v => v.FormatId == "postlive-720");
        Assert.False(postLive.IsDamagedOrBroken);
        Assert.False(postLive.HasMaybeDrm);

        Assert.True(media.VideoStreams.Single(v => v.FormatId == "damaged-1080").IsDamagedOrBroken);
        Assert.True(media.VideoStreams.Single(v => v.FormatId == "pot-missing-1080").IsMissingPot);
        Assert.True(media.AudioStreams.Single(a => a.FormatId == "140-broken").IsDamagedOrBroken);
        Assert.True(media.AudioStreams.Single(a => a.FormatId == "251-missing-pot").IsMissingPot);

        // Healthiest video ceiling excludes DAMAGED / MISSING POT streams (maybe-DRM still playable, so test separately too).
        Assert.Equal(1080, media.MaxNominalVideoTier);

        const string jsonPotOnly1080 = """
            {
              "id": "DEMO_POT_CEILING",
              "title": "Healthy 720 vs MISSING POT 1080",
              "formats": [
                {
                  "format_id": "pot-1080",
                  "ext": "mp4",
                  "vcodec": "vp9",
                  "acodec": "none",
                  "width": 1920,
                  "height": 1080,
                  "format_note": "1080p MISSING POT"
                },
                {
                  "format_id": "ok-720",
                  "ext": "mp4",
                  "vcodec": "avc1",
                  "acodec": "mp4a.40.2",
                  "width": 1280,
                  "height": 720
                }
              ]
            }
            """;
        using JsonDocument docCeiling = JsonDocument.Parse(jsonPotOnly1080);
        CanonicalMedia ceilingMedia = CanonicalMediaMapper.MapCanonicalMedia(docCeiling.RootElement, "anon", resolvedAsGuest: true);
        Assert.Equal(720, ceilingMedia.MaxNominalVideoTier);
        Assert.True(ceilingMedia.HasMissingPotStreams);
    }

    [Fact]
    public void MapCanonicalMedia_SortsVideoAndAudioStreamsDescendingByQuality()
    {
        const string json = """
            {
              "id": "DEMO_SORT_DESC",
              "title": "Unsorted Formats",
              "formats": [
                { "format_id": "v360", "ext": "mp4", "vcodec": "avc1.4d401e", "acodec": "none", "width": 640, "height": 360, "vbr": 600 },
                { "format_id": "v2160-pot", "ext": "webm", "vcodec": "vp9", "acodec": "none", "width": 3840, "height": 2160, "vbr": 16000, "format_note": "2160p MISSING POT" },
                { "format_id": "v1080-sdr", "ext": "mp4", "vcodec": "avc1.640028", "acodec": "none", "width": 1920, "height": 1080, "fps": 60, "vbr": 4200 },
                { "format_id": "v720", "ext": "mp4", "vcodec": "avc1.4d401f", "acodec": "none", "width": 1280, "height": 720, "vbr": 2200 },
                { "format_id": "v1080-hdr", "ext": "webm", "vcodec": "vp9.2", "acodec": "none", "width": 1920, "height": 1080, "fps": 60, "dynamic_range": "HDR10", "vbr": 5500 },
                { "format_id": "v2160-ok", "ext": "webm", "vcodec": "av01.0.12M.08", "acodec": "none", "width": 3840, "height": 2160, "fps": 60, "vbr": 18000 },
                { "format_id": "a64", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.5", "abr": 64 },
                { "format_id": "a251-broken", "ext": "webm", "vcodec": "none", "acodec": "opus", "abr": 160, "format_note": "DAMAGED" },
                { "format_id": "a128", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 128 },
                { "format_id": "a160", "ext": "webm", "vcodec": "none", "acodec": "opus", "abr": 160 }
              ]
            }
            """;

        using JsonDocument doc = JsonDocument.Parse(json);
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "anon");

        Assert.Equal(
            ["v2160-ok", "v1080-hdr", "v1080-sdr", "v720", "v360", "v2160-pot"],
            media.VideoStreams.Select(static v => v.FormatId).ToArray());

        Assert.Equal(
            ["a160", "a128", "a64", "a251-broken"],
            media.AudioStreams.Select(static a => a.FormatId).ToArray());
    }

    [Fact]
    public void ExtractThumbnails_SortsRealCoversAboveMidVideoFrames_AndSynthesizesTwitterOrig()
    {
        const string ytJson = """
            {
              "id": "rK5TyISxZ_M",
              "title": "RAYE - WHERE IS MY HUSBAND!",
              "thumbnails": [
                { "id": "0", "url": "https://i.ytimg.com/vi/rK5TyISxZ_M/3.jpg", "preference": -37 },
                { "id": "1", "url": "https://i.ytimg.com/vi/rK5TyISxZ_M/hqdefault.jpg?sqp=-oaymwEcCPYBEIoBSFXyq4qpAw4IARUAAIhCGAFwAcABBg==", "width": 480, "height": 360, "preference": -10 },
                { "id": "sd", "url": "https://i.ytimg.com/vi/rK5TyISxZ_M/sddefault.jpg", "preference": -5 },
                { "id": "hq1", "url": "https://i.ytimg.com/vi/rK5TyISxZ_M/hq1.jpg", "width": 480, "height": 360, "preference": -4 },
                { "id": "maxres", "url": "https://i.ytimg.com/vi/rK5TyISxZ_M/maxresdefault.jpg", "preference": -1 }
              ]
            }
            """;
        using JsonDocument ytDoc = JsonDocument.Parse(ytJson);
        CanonicalMedia ytMedia = CanonicalMediaMapper.MapCanonicalMedia(ytDoc.RootElement, "anon");

        Assert.Equal("maxres", ytMedia.Thumbnails[0].CandidateId);
        Assert.Equal(1280, ytMedia.Thumbnails[0].Width);
        Assert.Equal(720, ytMedia.Thumbnails[0].Height);
        // Auto-generated mid-video frames (/3.jpg, /hq1.jpg) must be sorted below real covers.
        int hq1Idx = ytMedia.Thumbnails.ToList().FindIndex(t => t.CandidateId == "hq1");
        int sdIdx = ytMedia.Thumbnails.ToList().FindIndex(t => t.CandidateId == "sd");
        int frame3Idx = ytMedia.Thumbnails.ToList().FindIndex(t => t.CandidateId == "0");
        Assert.True(sdIdx < hq1Idx);
        Assert.True(sdIdx < frame3Idx);

        const string xJson = """
            {
              "id": "1234567890",
              "extractor": "twitter",
              "title": "X Post",
              "thumbnails": [
                { "id": "large", "url": "https://pbs.twimg.com/media/AbCdEf?format=jpg&name=large", "width": 1200, "height": 900 }
              ]
            }
            """;
        using JsonDocument xDoc = JsonDocument.Parse(xJson);
        CanonicalMedia xMedia = CanonicalMediaMapper.MapCanonicalMedia(xDoc.RootElement, "anon");

        Assert.Equal("orig", xMedia.Thumbnails[0].CandidateId);
        Assert.Equal("jpg", xMedia.Thumbnails[0].Ext);
        Assert.Contains("name=orig", xMedia.Thumbnails[0].Url, StringComparison.Ordinal);
    }
}
