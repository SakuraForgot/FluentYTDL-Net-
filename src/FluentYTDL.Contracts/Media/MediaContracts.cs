using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;

namespace FluentYTDL.Contracts.Media;

[JsonConverter(typeof(JsonStringEnumConverter<FileSizeKind>))]
public enum FileSizeKind
{
    [JsonStringEnumMemberName("exact")]
    Exact,

    [JsonStringEnumMemberName("estimated")]
    Estimated,

    [JsonStringEnumMemberName("unknown")]
    Unknown,
}

[JsonConverter(typeof(JsonStringEnumConverter<DynamicRangeKind>))]
public enum DynamicRangeKind
{
    [JsonStringEnumMemberName("sdr")]
    Sdr,

    [JsonStringEnumMemberName("hdr10")]
    Hdr10,

    [JsonStringEnumMemberName("hdr10_plus")]
    Hdr10Plus,

    [JsonStringEnumMemberName("hlg")]
    Hlg,

    [JsonStringEnumMemberName("dolby_vision")]
    DolbyVision,

    [JsonStringEnumMemberName("unknown")]
    Unknown,
}

[JsonConverter(typeof(JsonStringEnumConverter<VideoCodecFamily>))]
public enum VideoCodecFamily
{
    [JsonStringEnumMemberName("avc1")]
    Avc1,

    [JsonStringEnumMemberName("hevc")]
    Hevc,

    [JsonStringEnumMemberName("vp9")]
    Vp9,

    [JsonStringEnumMemberName("av1")]
    Av1,

    [JsonStringEnumMemberName("unknown")]
    Unknown,
}

[JsonConverter(typeof(JsonStringEnumConverter<AudioCodecFamily>))]
public enum AudioCodecFamily
{
    [JsonStringEnumMemberName("aac")]
    Aac,

    [JsonStringEnumMemberName("opus")]
    Opus,

    [JsonStringEnumMemberName("mp3")]
    Mp3,

    [JsonStringEnumMemberName("flac")]
    Flac,

    [JsonStringEnumMemberName("vorbis")]
    Vorbis,

    [JsonStringEnumMemberName("ac3")]
    Ac3,

    [JsonStringEnumMemberName("eac3")]
    Eac3,

    [JsonStringEnumMemberName("unknown")]
    Unknown,
}

[JsonConverter(typeof(JsonStringEnumConverter<AudioTrackRole>))]
public enum AudioTrackRole
{
    [JsonStringEnumMemberName("original")]
    Original,

    [JsonStringEnumMemberName("default")]
    Default,

    [JsonStringEnumMemberName("dub")]
    Dub,

    [JsonStringEnumMemberName("descriptive")]
    Descriptive,

    [JsonStringEnumMemberName("unknown")]
    Unknown,
}

[JsonConverter(typeof(JsonStringEnumConverter<SubtitleSourceKind>))]
public enum SubtitleSourceKind
{
    [JsonStringEnumMemberName("manual")]
    Manual,

    [JsonStringEnumMemberName("asr")]
    Asr,

    [JsonStringEnumMemberName("auto_translated")]
    AutoTranslated,
}

[JsonConverter(typeof(JsonStringEnumConverter<ThumbnailProbeState>))]
public enum ThumbnailProbeState
{
    [JsonStringEnumMemberName("unprobed")]
    Unprobed,

    [JsonStringEnumMemberName("available")]
    Available,

    [JsonStringEnumMemberName("placeholder_too_small")]
    PlaceholderTooSmall,

    [JsonStringEnumMemberName("not_found")]
    NotFound,

    [JsonStringEnumMemberName("probe_failed")]
    ProbeFailed,
}

[JsonConverter(typeof(JsonStringEnumConverter<LiveBroadcastState>))]
public enum LiveBroadcastState
{
    [JsonStringEnumMemberName("not_live")]
    NotLive,

    [JsonStringEnumMemberName("is_live")]
    IsLive,

    [JsonStringEnumMemberName("is_upcoming")]
    IsUpcoming,

    [JsonStringEnumMemberName("was_live")]
    WasLive,

    [JsonStringEnumMemberName("post_live")]
    PostLive,
}

public sealed record VideoStreamFact(
    string FormatId,
    string Ext,
    int Width,
    int Height,
    int ShortEdge,
    int EffectiveShortEdge,
    int NominalTier,
    double? Fps,
    DynamicRangeKind DynamicRange,
    string? RawDynamicRange,
    VideoCodecFamily CodecFamily,
    string? RawVideoCodec,
    double? VideoBitrateKbps,
    double? TotalBitrateKbps,
    bool HasBundledAudio,
    long? SizeBytes,
    FileSizeKind SizeKind,
    string? Protocol,
    string? FormatNote,
    bool IsMissingPot = false,
    bool IsDamagedOrBroken = false,
    bool HasMaybeDrm = false);

public sealed record AudioStreamFact(
    string FormatId,
    string Ext,
    AudioCodecFamily CodecFamily,
    string? RawAudioCodec,
    string? LanguageCode,
    string? DisplayLanguage,
    AudioTrackRole Role,
    int? LanguagePreference,
    double? AudioBitrateKbps,
    int? SampleRateHz,
    int? Channels,
    long? SizeBytes,
    FileSizeKind SizeKind,
    string? FormatNote,
    bool IsMissingPot = false,
    bool IsDamagedOrBroken = false,
    bool HasMaybeDrm = false);

public sealed record SubtitleRepresentation(
    string Ext,
    string? Name);

public sealed record SubtitleTrackFact(
    string TrackId,
    string ExtractorLangKey,
    string TargetLanguage,
    string? SourceLanguage,
    string DisplayName,
    SubtitleSourceKind SourceKind,
    int QualityRank,
    IReadOnlyList<SubtitleRepresentation> Representations);

public sealed record ThumbnailCandidate(
    string CandidateId,
    string Url,
    string? Ext,
    int? Width,
    int? Height,
    int? Preference,
    ThumbnailProbeState ProbeState,
    long? ContentLengthBytes);

public sealed record MediaSummary(
    string MediaId,
    PlatformKind Platform,
    string CanonicalUrl,
    string Title,
    string? ChannelName,
    string? ChannelId,
    double? DurationSeconds,
    LiveBroadcastState LiveState,
    string? PreviewThumbnailUrl,
    int? PlaylistIndex,
    string? AvailabilityCode);

/// <param name="MissingPotVideoTier">The best tier YouTube has but did not hand out, because a verification token was missing.</param>
public sealed record CanonicalMedia(
    MediaSummary Summary,
    string? OriginalLanguage,
    IReadOnlyList<VideoStreamFact> VideoStreams,
    IReadOnlyList<AudioStreamFact> AudioStreams,
    IReadOnlyList<SubtitleTrackFact> SubtitleTracks,
    IReadOnlyList<ThumbnailCandidate> Thumbnails,
    int ChaptersCount,
    bool SabrRestrictedSuspected,
    int MaxNominalVideoTier,
    DateTimeOffset FetchedAtUtc,
    string AccountScopeKey,
    bool ResolvedAsGuest = false,
    bool HasMissingPotStreams = false,
    YtDlpChannelKind? YtDlpCore = null,
    int? MissingPotVideoTier = null,
    MediaTagFacts? Tags = null);
