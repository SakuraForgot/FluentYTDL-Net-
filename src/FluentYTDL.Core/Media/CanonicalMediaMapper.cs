using System.Text.Json;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Core.Planning;

namespace FluentYTDL.Core.Media;

public static class CanonicalMediaMapper
{
    private static readonly int[] NominalTiersDescending = [4320, 2160, 1440, 1080, 720, 480, 360, 240, 144];

    public static MediaSummary MapSummary(
        JsonElement root,
        PlatformKind defaultPlatform = PlatformKind.Youtube,
        int? playlistIndexFallback = null)
    {
        string mediaId = GetString(root, "id") ?? string.Empty;
        PlatformKind platform = DetectPlatformFromExtractor(root, defaultPlatform);
        string canonicalUrl = InferCanonicalUrl(root, mediaId, platform);
        string title = GetString(root, "title") ?? GetString(root, "fulltitle") ?? mediaId;
        string? channelName = GetString(root, "channel") ?? GetString(root, "uploader");
        string? channelId = GetString(root, "channel_id") ?? GetString(root, "uploader_id");
        double? duration = GetDouble(root, "duration");
        LiveBroadcastState liveState = ParseLiveState(root);
        string? previewThumb = InferPreviewThumbnailUrl(root);
        int? playlistIndex = GetInt32(root, "playlist_index") ?? playlistIndexFallback;
        string? availability = GetString(root, "availability");

        return new MediaSummary(
            MediaId: mediaId,
            Platform: platform,
            CanonicalUrl: canonicalUrl,
            Title: title,
            ChannelName: channelName,
            ChannelId: channelId,
            DurationSeconds: duration,
            LiveState: liveState,
            PreviewThumbnailUrl: previewThumb,
            PlaylistIndex: playlistIndex,
            AvailabilityCode: availability);
    }

    public static CanonicalMedia MapCanonicalMedia(
        JsonElement root,
        string accountScopeKey,
        DateTimeOffset? fetchedAtUtc = null,
        PlatformKind defaultPlatform = PlatformKind.Youtube,
        bool sabrDetectedInStderr = false,
        bool resolvedAsGuest = false)
    {
        MediaSummary summary = MapSummary(root, defaultPlatform);
        string? originalLanguage = DetectOriginalLanguage(root);

        List<VideoStreamFact> videoStreams = [];
        List<AudioStreamFact> audioStreams = [];

        if (root.TryGetProperty("formats", out JsonElement formatsElem) && formatsElem.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement f in formatsElem.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string formatId = GetString(f, "format_id") ?? string.Empty;
                if (formatId.Length == 0)
                {
                    continue;
                }

                string ext = (GetString(f, "ext") ?? "unknown").Trim().ToLowerInvariant();
                string? rawVcodec = GetString(f, "vcodec");
                string? rawAcodec = GetString(f, "acodec");
                string? videoExt = GetString(f, "video_ext");
                string? audioExt = GetString(f, "audio_ext");
                string? resolution = GetString(f, "resolution");

                if (string.Equals(ext, "mhtml", StringComparison.Ordinal)
                    || string.Equals(rawVcodec, "images", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool hasMaybeDrm = false;
                if (f.TryGetProperty("has_drm", out JsonElement drmElem))
                {
                    if (drmElem.ValueKind == JsonValueKind.True)
                    {
                        continue;
                    }

                    hasMaybeDrm = drmElem.ValueKind == JsonValueKind.String
                        && string.Equals(drmElem.GetString()?.Trim(), "maybe", StringComparison.OrdinalIgnoreCase);
                }

                bool hasVideo = (!string.IsNullOrEmpty(rawVcodec) && !string.Equals(rawVcodec, "none", StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(videoExt)
                        && !string.Equals(videoExt, "none", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(resolution, "audio only", StringComparison.OrdinalIgnoreCase));

                bool hasAudio = (!string.IsNullOrEmpty(rawAcodec) && !string.Equals(rawAcodec, "none", StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(audioExt) && !string.Equals(audioExt, "none", StringComparison.OrdinalIgnoreCase));

                (long? sizeBytes, FileSizeKind sizeKind) = ParseSize(f);
                string? formatNote = GetString(f, "format_note");
                string? protocol = GetString(f, "protocol");
                bool isMissingPot = HasMissingPotFormatNote(formatNote);
                bool isDamagedOrBroken = HasDamagedOrBrokenFormatNote(formatNote);

                if (hasVideo)
                {
                    int width = GetInt32(f, "width") ?? 0;
                    int height = GetInt32(f, "height") ?? 0;
                    int shortEdge = width > 0 && height > 0 ? Math.Min(width, height) : Math.Max(width, height);
                    int effectiveShortEdge = ComputeEffectiveShortEdge(width, height);
                    int nominalTier = MapToNominalTier(effectiveShortEdge);

                    if (shortEdge <= 0 && effectiveShortEdge <= 0)
                    {
                        continue;
                    }

                    string? rawDr = GetString(f, "dynamic_range");
                    videoStreams.Add(new VideoStreamFact(
                        FormatId: formatId,
                        Ext: ext,
                        Width: width,
                        Height: height,
                        ShortEdge: shortEdge,
                        EffectiveShortEdge: effectiveShortEdge,
                        NominalTier: nominalTier,
                        Fps: GetDouble(f, "fps"),
                        DynamicRange: ParseDynamicRange(rawDr),
                        RawDynamicRange: rawDr,
                        CodecFamily: ParseVideoCodecFamily(rawVcodec),
                        RawVideoCodec: rawVcodec,
                        VideoBitrateKbps: GetDouble(f, "vbr"),
                        TotalBitrateKbps: GetDouble(f, "tbr"),
                        HasBundledAudio: hasAudio,
                        SizeBytes: sizeBytes,
                        SizeKind: sizeKind,
                        Protocol: protocol,
                        FormatNote: formatNote,
                        IsMissingPot: isMissingPot,
                        IsDamagedOrBroken: isDamagedOrBroken,
                        HasMaybeDrm: hasMaybeDrm));
                }
                else if (hasAudio)
                {
                    string? lang = GetString(f, "language");
                    int? langPref = GetStrictInt32(f, "language_preference");
                    AudioTrackRole role = InferAudioTrackRole(langPref, lang, formatNote);
                    double? abr = GetDouble(f, "abr") ?? GetDouble(f, "tbr");

                    audioStreams.Add(new AudioStreamFact(
                        FormatId: formatId,
                        Ext: ext,
                        CodecFamily: ParseAudioCodecFamily(rawAcodec, ext),
                        RawAudioCodec: rawAcodec,
                        LanguageCode: lang,
                        DisplayLanguage: GetString(f, "language_name") ?? lang,
                        Role: role,
                        LanguagePreference: langPref,
                        AudioBitrateKbps: abr,
                        SampleRateHz: GetInt32(f, "asr"),
                        Channels: GetInt32(f, "audio_channels"),
                        SizeBytes: sizeBytes,
                        SizeKind: sizeKind,
                        FormatNote: formatNote,
                        IsMissingPot: isMissingPot,
                        IsDamagedOrBroken: isDamagedOrBroken,
                        HasMaybeDrm: hasMaybeDrm));
                }
            }
        }

        List<SubtitleTrackFact> subtitleTracks = ExtractSubtitles(root, originalLanguage);
        List<ThumbnailCandidate> thumbnails = ExtractThumbnails(root);

        int chaptersCount = 0;
        if (root.TryGetProperty("chapters", out JsonElement chElem) && chElem.ValueKind == JsonValueKind.Array)
        {
            chaptersCount = chElem.GetArrayLength();
        }

        List<VideoStreamFact> healthyVideos = videoStreams
            .Where(v => !v.IsMissingPot && !v.IsDamagedOrBroken)
            .ToList();
        int maxNominalTier = healthyVideos.Count > 0
            ? healthyVideos.Max(v => v.NominalTier)
            : (videoStreams.Count > 0 ? videoStreams.Max(v => v.NominalTier) : 0);
        bool hasMissingPotStreams = videoStreams.Any(v => v.IsMissingPot)
            || audioStreams.Any(a => a.IsMissingPot);

        List<VideoStreamFact> sortedVideos = videoStreams
            .OrderByDescending(v => !v.IsDamagedOrBroken ? 1 : 0)
            .ThenByDescending(v => !v.IsMissingPot ? 1 : 0)
            .ThenByDescending(v => !v.HasMaybeDrm ? 1 : 0)
            .ThenByDescending(v => v.NominalTier)
            .ThenByDescending(v => Math.Max(v.Width, v.Height))
            .ThenByDescending(v => DynamicRangeRank(v.DynamicRange))
            .ThenByDescending(v => (int)Math.Round(v.Fps ?? 0))
            .ThenByDescending(v => VideoCodecRank(v.CodecFamily))
            .ThenByDescending(v => v.VideoBitrateKbps ?? v.TotalBitrateKbps ?? 0)
            .ThenByDescending(v => v.SizeBytes ?? 0)
            .ThenBy(v => v.FormatId, StringComparer.Ordinal)
            .ToList();

        List<AudioStreamFact> sortedAudios = audioStreams
            .OrderByDescending(a => !a.IsDamagedOrBroken ? 1 : 0)
            .ThenByDescending(a => !a.IsMissingPot ? 1 : 0)
            .ThenByDescending(a => !a.HasMaybeDrm ? 1 : 0)
            .ThenByDescending(a => (long)Math.Round(a.AudioBitrateKbps ?? 0))
            .ThenByDescending(a => AudioRoleRank(a.Role))
            .ThenByDescending(a => AudioCodecRank(a.CodecFamily))
            .ThenByDescending(a => a.SizeBytes ?? 0)
            .ThenBy(a => a.FormatId, StringComparer.Ordinal)
            .ToList();

        return new CanonicalMedia(
            Summary: summary,
            OriginalLanguage: originalLanguage,
            VideoStreams: sortedVideos,
            AudioStreams: sortedAudios,
            SubtitleTracks: subtitleTracks,
            Thumbnails: thumbnails,
            ChaptersCount: chaptersCount,
            SabrRestrictedSuspected: sabrDetectedInStderr,
            MaxNominalVideoTier: maxNominalTier,
            FetchedAtUtc: fetchedAtUtc ?? DateTimeOffset.UtcNow,
            AccountScopeKey: accountScopeKey,
            ResolvedAsGuest: resolvedAsGuest,
            HasMissingPotStreams: hasMissingPotStreams,
            Tags: MediaTagReader.Read(root));
    }

    private static int DynamicRangeRank(DynamicRangeKind dr) => dr switch
    {
        DynamicRangeKind.DolbyVision => 4,
        DynamicRangeKind.Hdr10Plus => 3,
        DynamicRangeKind.Hdr10 => 2,
        DynamicRangeKind.Hlg => 1,
        _ => 0,
    };

    private static int VideoCodecRank(VideoCodecFamily codec) => codec switch
    {
        VideoCodecFamily.Av1 => 4,
        VideoCodecFamily.Hevc => 3,
        VideoCodecFamily.Vp9 => 2,
        VideoCodecFamily.Avc1 => 1,
        _ => 0,
    };

    private static int AudioRoleRank(AudioTrackRole role) => role switch
    {
        AudioTrackRole.Original => 4,
        AudioTrackRole.Default => 3,
        AudioTrackRole.Dub or AudioTrackRole.Unknown => 2,
        AudioTrackRole.Descriptive => 1,
        _ => 0,
    };

    private static int AudioCodecRank(AudioCodecFamily codec) => codec switch
    {
        AudioCodecFamily.Flac => 5,
        AudioCodecFamily.Eac3 or AudioCodecFamily.Ac3 => 4,
        AudioCodecFamily.Opus => 3,
        AudioCodecFamily.Aac => 2,
        AudioCodecFamily.Mp3 or AudioCodecFamily.Vorbis => 1,
        _ => 0,
    };

    private static bool HasDamagedOrBrokenFormatNote(string? formatNote)
    {
        if (string.IsNullOrWhiteSpace(formatNote))
        {
            return false;
        }

        foreach (string segment in formatNote.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(segment, "DAMAGED", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segment, "BROKEN", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasMissingPotFormatNote(string? formatNote)
    {
        if (string.IsNullOrWhiteSpace(formatNote))
        {
            return false;
        }

        foreach (string segment in formatNote.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(segment, "MISSING POT", StringComparison.OrdinalIgnoreCase)
                || segment.EndsWith(" MISSING POT", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static int ComputeEffectiveShortEdge(int width, int height)
    {
        if (width <= 0 && height <= 0)
        {
            return 0;
        }

        if (width <= 0)
        {
            return height;
        }

        if (height <= 0)
        {
            return width;
        }

        int shortEdge = Math.Min(width, height);
        int longEdge = Math.Max(width, height);
        int derived16x9Short = (int)Math.Round(longEdge * 9.0 / 16.0);
        return Math.Max(shortEdge, derived16x9Short);
    }

    public static int MapToNominalTier(int effectiveShortEdge)
    {
        if (effectiveShortEdge <= 0)
        {
            return 0;
        }

        foreach (int tier in NominalTiersDescending)
        {
            int threshold = tier switch
            {
                4320 => 4200,
                2160 => 2100,
                1440 => 1400,
                1080 => 1050,
                720 => 700,
                480 => 460,
                360 => 340,
                240 => 220,
                144 => 120,
                _ => tier,
            };
            if (effectiveShortEdge >= threshold)
            {
                return tier;
            }
        }

        return effectiveShortEdge;
    }

    private static List<SubtitleTrackFact> ExtractSubtitles(JsonElement root, string? originalLang)
    {
        List<SubtitleTrackFact> tracks = [];
        ReadSubtitleDictionary(root, "subtitles", isAutoCollection: false, originalLang, tracks);
        ReadSubtitleDictionary(root, "automatic_captions", isAutoCollection: true, originalLang, tracks);
        return tracks;
    }

    private static void ReadSubtitleDictionary(
        JsonElement root,
        string propertyName,
        bool isAutoCollection,
        string? originalLang,
        List<SubtitleTrackFact> tracks)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement dict) || dict.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (JsonProperty entry in dict.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Array || entry.Value.GetArrayLength() == 0)
            {
                continue;
            }

            List<SubtitleRepresentation> reps = [];
            string? firstName = null;
            foreach (JsonElement item in entry.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string ext = (GetString(item, "ext") ?? "vtt").Trim().ToLowerInvariant();
                string? name = GetString(item, "name");
                firstName ??= name;
                reps.Add(new SubtitleRepresentation(ext, name));
            }

            if (reps.Count == 0)
            {
                continue;
            }

            string key = entry.Name;
            SubtitleSourceKind kind = !isAutoCollection
                ? SubtitleSourceKind.Manual
                : IsAsrTrack(key, firstName, originalLang)
                    ? SubtitleSourceKind.Asr
                    : SubtitleSourceKind.AutoTranslated;

            int rank = kind switch
            {
                SubtitleSourceKind.Manual => 0,
                SubtitleSourceKind.Asr => 1,
                _ => 2,
            };

            string kindWire = kind switch
            {
                SubtitleSourceKind.Manual => "manual",
                SubtitleSourceKind.Asr => "asr",
                _ => "auto_translated",
            };

            (string targetLang, string? sourceLang) = Bcp47.SplitTranslatedKey(key);
            tracks.Add(new SubtitleTrackFact(
                TrackId: $"{kindWire}:{key}",
                ExtractorLangKey: key,
                TargetLanguage: targetLang,
                SourceLanguage: sourceLang,
                DisplayName: string.IsNullOrWhiteSpace(firstName) ? key : firstName,
                SourceKind: kind,
                QualityRank: rank,
                Representations: reps));
        }
    }

    private static bool IsAsrTrack(string langKey, string? firstName, string? originalLang)
    {
        if (langKey.EndsWith("-orig", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        (string target, string? source) = Bcp47.SplitTranslatedKey(langKey);
        if (!string.IsNullOrEmpty(source) && Bcp47.Matches(target, source, Bcp47.TierAlias))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(originalLang) && Bcp47.Matches(originalLang, langKey, Bcp47.TierAlias))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(firstName))
        {
            string lower = firstName.ToLowerInvariant();
            if (lower.Contains("asr", StringComparison.Ordinal) || lower.Contains("auto-generated", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static List<ThumbnailCandidate> ExtractThumbnails(JsonElement root)
    {
        List<ThumbnailCandidate> list = [];
        HashSet<string> seenUrls = new(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("thumbnails", out JsonElement thumbs) && thumbs.ValueKind == JsonValueKind.Array)
        {
            int idx = 0;
            foreach (JsonElement t in thumbs.EnumerateArray())
            {
                idx++;
                if (t.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? url = GetString(t, "url")?.Trim();
                if (string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }

                string id = GetString(t, "id") ?? $"thumb_{idx}";
                string? rawExt = GetString(t, "ext");
                string? ext = InferImageExtension(url, rawExt);
                int? w = GetInt32(t, "width");
                int? h = GetInt32(t, "height");
                if (w is null or <= 0 || h is null or <= 0)
                {
                    (int? inferredW, int? inferredH) = InferNominalDimensions(url, id);
                    w ??= inferredW;
                    h ??= inferredH;
                }

                int? pref = GetInt32(t, "preference");
                if (seenUrls.Add(url))
                {
                    list.Add(new ThumbnailCandidate(
                        CandidateId: id,
                        Url: url,
                        Ext: ext,
                        Width: w,
                        Height: h,
                        Preference: pref,
                        ProbeState: ThumbnailProbeState.Unprobed,
                        ContentLengthBytes: null));
                }

                if (TryBuildTwitterOrigUrl(url, out string origUrl) && seenUrls.Add(origUrl))
                {
                    list.Add(new ThumbnailCandidate(
                        CandidateId: "orig",
                        Url: origUrl,
                        Ext: ext ?? InferImageExtension(origUrl, rawExt),
                        Width: null,
                        Height: null,
                        Preference: Math.Max(pref ?? 0, 100),
                        ProbeState: ThumbnailProbeState.Unprobed,
                        ContentLengthBytes: null));
                }
            }
        }

        if (list.Count == 0)
        {
            string? topThumb = GetString(root, "thumbnail")?.Trim();
            if (!string.IsNullOrWhiteSpace(topThumb))
            {
                (int? inferredW, int? inferredH) = InferNominalDimensions(topThumb, "primary");
                list.Add(new ThumbnailCandidate(
                    CandidateId: "primary",
                    Url: topThumb,
                    Ext: InferImageExtension(topThumb),
                    Width: inferredW,
                    Height: inferredH,
                    Preference: 0,
                    ProbeState: ThumbnailProbeState.Unprobed,
                    ContentLengthBytes: null));
            }
        }

        return SortThumbnails(list).ToList();
    }

    public static IReadOnlyList<ThumbnailCandidate> SortThumbnails(IEnumerable<ThumbnailCandidate> candidates)
    {
        Dictionary<string, ThumbnailCandidate> deduped = new(StringComparer.OrdinalIgnoreCase);
        foreach (ThumbnailCandidate c in candidates)
        {
            if (string.IsNullOrWhiteSpace(c.Url))
            {
                continue;
            }

            if (!deduped.TryGetValue(c.Url, out ThumbnailCandidate? existing)
                || ThumbnailRecordCompleteness(c) > ThumbnailRecordCompleteness(existing))
            {
                deduped[c.Url] = c;
            }
        }

        return deduped.Values
            .OrderByDescending(ProbeStateSortRank)
            .ThenByDescending(c => !IsAutoGeneratedFrame(c) ? 1 : 0)
            .ThenByDescending(c => c.ProbeState == ThumbnailProbeState.Unprobed && IsMaxResCandidate(c) ? 1 : 0)
            .ThenByDescending(c => (long)(c.Width ?? 0) * (c.Height ?? 0))
            .ThenByDescending(c => IsMaxResCandidate(c) ? 1 : 0)
            .ThenByDescending(c => !IsCroppedVariant(c.Url) ? 1 : 0)
            .ThenByDescending(c => NativeRasterSortRank(c.Ext))
            .ThenByDescending(c => c.Preference ?? int.MinValue)
            .ThenBy(c => c.CandidateId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int ThumbnailRecordCompleteness(ThumbnailCandidate c) =>
        (ProbeStateSortRank(c) * 100)
        + (c.ContentLengthBytes is > 0 ? 10 : 0)
        + (c.Width is > 0 && c.Height is > 0 ? 5 : 0)
        + (!string.IsNullOrEmpty(c.Ext) ? 2 : 0);

    private static int ProbeStateSortRank(ThumbnailCandidate c) => c.ProbeState switch
    {
        ThumbnailProbeState.Available => 3,
        ThumbnailProbeState.Unprobed => 2,
        ThumbnailProbeState.ProbeFailed => 1,
        ThumbnailProbeState.PlaceholderTooSmall => 0,
        ThumbnailProbeState.NotFound => 0,
        _ => 1,
    };

    private static int NativeRasterSortRank(string? ext) =>
        string.Equals(ext, "png", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ext, "jpg", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ext, "jpeg", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;

    private static bool IsMaxResCandidate(ThumbnailCandidate c) =>
        c.Url.Contains("maxresdefault", StringComparison.OrdinalIgnoreCase)
        || c.Url.Contains("name=orig", StringComparison.OrdinalIgnoreCase)
        || string.Equals(c.CandidateId, "orig", StringComparison.OrdinalIgnoreCase);

    private static bool IsCroppedVariant(string url) =>
        url.Contains("?sqp=", StringComparison.OrdinalIgnoreCase)
        || url.Contains("&sqp=", StringComparison.OrdinalIgnoreCase);

    public static bool IsAutoGeneratedFrame(ThumbnailCandidate c)
    {
        if (!Uri.TryCreate(c.Url, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        string fileName = Path.GetFileNameWithoutExtension(uri.AbsolutePath);
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        return fileName is "0" or "1" or "2" or "3"
            or "hq1" or "hq2" or "hq3"
            or "mq1" or "mq2" or "mq3"
            or "sd1" or "sd2" or "sd3"
            or "maxres1" or "maxres2" or "maxres3";
    }

    private static (int? Width, int? Height) InferNominalDimensions(string url, string candidateId)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return (null, null);
        }

        string fileName = Path.GetFileNameWithoutExtension(uri.AbsolutePath).ToLowerInvariant();
        if (fileName is "maxresdefault" or "maxres1" or "maxres2" or "maxres3" or "hq720")
        {
            return (1280, 720);
        }

        if (fileName is "sddefault" or "sd1" or "sd2" or "sd3")
        {
            return (640, 480);
        }

        if (fileName is "hqdefault" or "hq1" or "hq2" or "hq3")
        {
            return (480, 360);
        }

        if (fileName is "mqdefault" or "mq1" or "mq2" or "mq3")
        {
            return (320, 180);
        }

        if (fileName is "default" or "0" or "1" or "2" or "3"
            || string.Equals(candidateId, "0", StringComparison.Ordinal))
        {
            return (120, 90);
        }

        return (null, null);
    }

    private static string? InferImageExtension(string url, string? rawExt = null)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            string? pathExt = NormalizeImageExt(Path.GetExtension(uri.AbsolutePath).TrimStart('.'));
            if (pathExt is not null)
            {
                return pathExt;
            }

            if (!string.IsNullOrEmpty(uri.Query))
            {
                string q = uri.Query.TrimStart('?');
                foreach (string part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = part.IndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }

                    string key = Uri.UnescapeDataString(part[..eq]);
                    if (string.Equals(key, "format", StringComparison.OrdinalIgnoreCase))
                    {
                        string val = Uri.UnescapeDataString(part[(eq + 1)..]);
                        string? qExt = NormalizeImageExt(val);
                        if (qExt is not null)
                        {
                            return qExt;
                        }
                    }
                }
            }
        }

        return NormalizeImageExt(rawExt);
    }

    private static string? NormalizeImageExt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string lower = raw.Trim().TrimStart('.').ToLowerInvariant();
        return lower switch
        {
            "jpeg" or "jpg" => "jpg",
            "png" => "png",
            "webp" => "webp",
            _ => null,
        };
    }

    private static bool TryBuildTwitterOrigUrl(string url, out string origUrl)
    {
        origUrl = string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || !uri.Host.EndsWith("twimg.com", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.Contains("/media/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (uri.Query.Contains("name=orig", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        List<string> pairs = [];
        bool replaced = false;
        foreach (string part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            string key = eq >= 0 ? Uri.UnescapeDataString(part[..eq]) : Uri.UnescapeDataString(part);
            if (string.Equals(key, "name", StringComparison.OrdinalIgnoreCase))
            {
                pairs.Add("name=orig");
                replaced = true;
            }
            else
            {
                pairs.Add(part);
            }
        }

        if (!replaced)
        {
            pairs.Add("name=orig");
        }

        var builder = new UriBuilder(uri)
        {
            Query = string.Join("&", pairs),
        };
        origUrl = builder.Uri.AbsoluteUri;
        return true;
    }

    private static string? InferPreviewThumbnailUrl(JsonElement root)
    {
        if (root.TryGetProperty("thumbnails", out JsonElement thumbs) && thumbs.ValueKind == JsonValueKind.Array)
        {
            HashSet<string> preferred = new(["mqdefault", "medium", "default", "sddefault", "hqdefault"], StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement t in thumbs.EnumerateArray())
            {
                if (t.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? id = GetString(t, "id");
                string? url = GetString(t, "url");
                if (!string.IsNullOrEmpty(id) && preferred.Contains(id) && !string.IsNullOrEmpty(url))
                {
                    return url;
                }
            }

            foreach (JsonElement t in thumbs.EnumerateArray())
            {
                if (t.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                int w = GetInt32(t, "width") ?? 0;
                string? url = GetString(t, "url");
                if (w is >= 200 and <= 400 && !string.IsNullOrEmpty(url))
                {
                    return url;
                }
            }
        }

        List<ThumbnailCandidate> sorted = ExtractThumbnails(root);
        if (sorted.Count > 0)
        {
            return sorted[0].Url;
        }

        return GetString(root, "thumbnail");
    }

    private static string? DetectOriginalLanguage(JsonElement root)
    {
        string? topLang = GetString(root, "language");
        if (!string.IsNullOrWhiteSpace(topLang))
        {
            return topLang.Trim();
        }

        if (root.TryGetProperty("formats", out JsonElement formats) && formats.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement f in formats.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                int? pref = GetStrictInt32(f, "language_preference");
                if (pref >= 10)
                {
                    string? lang = GetString(f, "language");
                    if (!string.IsNullOrWhiteSpace(lang))
                    {
                        return lang.Trim();
                    }
                }
            }
        }

        return null;
    }

    private static AudioTrackRole InferAudioTrackRole(int? pref, string? lang, string? formatNote)
    {
        if (pref is int p)
        {
            if (p >= 10)
            {
                return AudioTrackRole.Original;
            }

            if (p >= 5)
            {
                return AudioTrackRole.Default;
            }

            if (p <= -10)
            {
                return AudioTrackRole.Descriptive;
            }

            if (p < 0)
            {
                return AudioTrackRole.Dub;
            }

            return AudioTrackRole.Unknown;
        }

        string l = (lang ?? string.Empty).Trim().ToLowerInvariant();
        string note = (formatNote ?? string.Empty).Trim().ToLowerInvariant();

        if (l.EndsWith("-desc", StringComparison.Ordinal) || note.Contains("descriptive", StringComparison.Ordinal))
        {
            return AudioTrackRole.Descriptive;
        }

        if (note.Contains("original", StringComparison.Ordinal) || l is "orig" or "original")
        {
            return AudioTrackRole.Original;
        }

        if (note.Contains("default", StringComparison.Ordinal))
        {
            return AudioTrackRole.Default;
        }

        return AudioTrackRole.Unknown;
    }

    private static DynamicRangeKind ParseDynamicRange(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DynamicRangeKind.Unknown;
        }

        return raw.Trim().ToUpperInvariant() switch
        {
            "SDR" => DynamicRangeKind.Sdr,
            "HDR10" => DynamicRangeKind.Hdr10,
            "HDR10+" or "HDR10PLUS" => DynamicRangeKind.Hdr10Plus,
            "HLG" => DynamicRangeKind.Hlg,
            "DV" or "DOLBY VISION" or "DOLBY_VISION" => DynamicRangeKind.DolbyVision,
            _ => DynamicRangeKind.Unknown,
        };
    }

    private static VideoCodecFamily ParseVideoCodecFamily(string? raw)
    {
        string norm = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (norm.Length == 0 || norm == "none")
        {
            return VideoCodecFamily.Unknown;
        }

        if (norm.StartsWith("avc", StringComparison.Ordinal) || norm.StartsWith("h264", StringComparison.Ordinal))
        {
            return VideoCodecFamily.Avc1;
        }

        if (norm.StartsWith("hev", StringComparison.Ordinal) || norm.StartsWith("hvc", StringComparison.Ordinal) || norm.StartsWith("h265", StringComparison.Ordinal))
        {
            return VideoCodecFamily.Hevc;
        }

        if (norm.StartsWith("vp9", StringComparison.Ordinal) || norm.StartsWith("vp09", StringComparison.Ordinal))
        {
            return VideoCodecFamily.Vp9;
        }

        if (norm.StartsWith("av01", StringComparison.Ordinal) || norm == "av1")
        {
            return VideoCodecFamily.Av1;
        }

        return VideoCodecFamily.Unknown;
    }

    private static AudioCodecFamily ParseAudioCodecFamily(string? raw, string ext)
    {
        string norm = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (norm.StartsWith("mp4a", StringComparison.Ordinal) || norm.Contains("aac", StringComparison.Ordinal))
        {
            return AudioCodecFamily.Aac;
        }

        if (norm.Contains("opus", StringComparison.Ordinal))
        {
            return AudioCodecFamily.Opus;
        }

        if (norm.Contains("mp3", StringComparison.Ordinal) || norm == "mp4a.40.34")
        {
            return AudioCodecFamily.Mp3;
        }

        if (norm.Contains("flac", StringComparison.Ordinal))
        {
            return AudioCodecFamily.Flac;
        }

        if (norm.Contains("vorbis", StringComparison.Ordinal))
        {
            return AudioCodecFamily.Vorbis;
        }

        if (norm.Contains("ec-3", StringComparison.Ordinal) || norm.Contains("eac3", StringComparison.Ordinal))
        {
            return AudioCodecFamily.Eac3;
        }

        if (norm.Contains("ac-3", StringComparison.Ordinal) || norm.Contains("ac3", StringComparison.Ordinal))
        {
            return AudioCodecFamily.Ac3;
        }

        return ext switch
        {
            "m4a" or "aac" => AudioCodecFamily.Aac,
            "opus" => AudioCodecFamily.Opus,
            "mp3" => AudioCodecFamily.Mp3,
            "flac" => AudioCodecFamily.Flac,
            _ => AudioCodecFamily.Unknown,
        };
    }

    private static LiveBroadcastState ParseLiveState(JsonElement root)
    {
        string? liveStatus = GetString(root, "live_status");
        if (!string.IsNullOrEmpty(liveStatus))
        {
            return liveStatus.Trim().ToLowerInvariant() switch
            {
                "is_live" => LiveBroadcastState.IsLive,
                "is_upcoming" => LiveBroadcastState.IsUpcoming,
                "was_live" => LiveBroadcastState.WasLive,
                "post_live" => LiveBroadcastState.PostLive,
                _ => LiveBroadcastState.NotLive,
            };
        }

        if (root.TryGetProperty("is_live", out JsonElement isLive) && isLive.ValueKind == JsonValueKind.True)
        {
            return LiveBroadcastState.IsLive;
        }

        return LiveBroadcastState.NotLive;
    }

    private static PlatformKind DetectPlatformFromExtractor(JsonElement root, PlatformKind fallback)
    {
        string? ie = GetString(root, "extractor_key") ?? GetString(root, "extractor");
        if (string.IsNullOrEmpty(ie))
        {
            return fallback;
        }

        string lower = ie.ToLowerInvariant();
        if (lower.Contains("youtube", StringComparison.Ordinal))
        {
            return PlatformKind.Youtube;
        }

        if (lower.Contains("twitter", StringComparison.Ordinal))
        {
            return PlatformKind.Twitter;
        }

        return fallback;
    }

    private static string InferCanonicalUrl(JsonElement root, string mediaId, PlatformKind platform)
    {
        foreach (string key in (string[])["webpage_url", "original_url"])
        {
            string? val = GetString(root, key);
            if (!string.IsNullOrWhiteSpace(val) && (val.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || val.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                return val.Trim();
            }
        }

        string? url = GetString(root, "url");
        if (!string.IsNullOrWhiteSpace(url) && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return url.Trim();
        }

        if (platform == PlatformKind.Youtube && mediaId.Length > 0)
        {
            return $"https://www.youtube.com/watch?v={mediaId}";
        }

        return url ?? string.Empty;
    }

    private static (long? SizeBytes, FileSizeKind Kind) ParseSize(JsonElement f)
    {
        long? exact = GetInt64(f, "filesize");
        if (exact > 0)
        {
            return (exact, FileSizeKind.Exact);
        }

        long? approx = GetInt64(f, "filesize_approx");
        if (approx > 0)
        {
            return (approx, FileSizeKind.Estimated);
        }

        return (null, FileSizeKind.Unknown);
    }

    private static string? GetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static int? GetStrictInt32(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int num)
            ? num
            : null;

    private static int? GetInt32(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out JsonElement val))
        {
            return null;
        }

        if (val.ValueKind == JsonValueKind.Number)
        {
            if (val.TryGetInt32(out int i))
            {
                return i;
            }

            if (val.TryGetDouble(out double d))
            {
                return (int)Math.Round(d);
            }
        }

        return null;
    }

    private static long? GetInt64(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out long l)
            ? l
            : null;

    private static double? GetDouble(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.Number && val.TryGetDouble(out double d)
            ? d
            : null;
}
