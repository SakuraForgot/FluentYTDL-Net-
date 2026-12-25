using System.Text.Json.Serialization;

namespace FluentYTDL.Contracts.Routing;

[JsonConverter(typeof(JsonStringEnumConverter<PlatformKind>))]
public enum PlatformKind
{
    [JsonStringEnumMemberName("youtube")]
    Youtube,

    [JsonStringEnumMemberName("twitter")]
    Twitter,

    [JsonStringEnumMemberName("unknown")]
    Unknown,
}

[JsonConverter(typeof(JsonStringEnumConverter<UrlTargetKind>))]
public enum UrlTargetKind
{
    [JsonStringEnumMemberName("yt_video")]
    YtVideo,

    [JsonStringEnumMemberName("yt_video_in_playlist")]
    YtVideoInPlaylist,

    [JsonStringEnumMemberName("yt_playlist")]
    YtPlaylist,

    [JsonStringEnumMemberName("yt_channel")]
    YtChannel,

    [JsonStringEnumMemberName("yt_custom_path")]
    YtCustomPath,

    [JsonStringEnumMemberName("yt_search")]
    YtSearch,

    [JsonStringEnumMemberName("x_status")]
    XStatus,

    [JsonStringEnumMemberName("unsupported")]
    Unsupported,

    [JsonStringEnumMemberName("invalid")]
    Invalid,
}

[JsonConverter(typeof(JsonStringEnumConverter<PlaylistKind>))]
public enum PlaylistKind
{
    [JsonStringEnumMemberName("none")]
    None,

    [JsonStringEnumMemberName("standard")]
    Standard,

    [JsonStringEnumMemberName("mix_radio")]
    MixRadio,
}

[JsonConverter(typeof(JsonStringEnumConverter<ChannelTabKind>))]
public enum ChannelTabKind
{
    [JsonStringEnumMemberName("videos")]
    Videos,

    [JsonStringEnumMemberName("shorts")]
    Shorts,

    [JsonStringEnumMemberName("streams")]
    Streams,

    [JsonStringEnumMemberName("releases")]
    Releases,

    [JsonStringEnumMemberName("playlists")]
    Playlists,
}

[JsonConverter(typeof(JsonStringEnumConverter<DisambiguationScope>))]
public enum DisambiguationScope
{
    [JsonStringEnumMemberName("single_video")]
    SingleVideo,

    [JsonStringEnumMemberName("playlist")]
    Playlist,
}

public sealed record ParsedUrlTarget(
    string OriginalInput,
    string NormalizedUrl,
    PlatformKind Platform,
    UrlTargetKind TargetKind,
    bool Accepted,
    string? RejectionCode,
    string? VideoId,
    string? ListId,
    PlaylistKind ListKind,
    string? ChannelIdentifier,
    ChannelTabKind? ChannelTab,
    string? SearchQuery,
    int? StartTimestampSeconds,
    bool IsShortsPath,
    bool IsLivePath,
    bool NeedsRemoteProbe,
    PlatformKind? CookiePlatform,
    DisambiguationScope SuggestedDefaultScope);

public sealed record BatchParseResult(
    IReadOnlyList<ParsedUrlTarget> Targets);
