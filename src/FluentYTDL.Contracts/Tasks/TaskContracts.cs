using System.Text.Json.Serialization;

namespace FluentYTDL.Contracts.Tasks;

[JsonConverter(typeof(JsonStringEnumConverter<TaskStatusKind>))]
public enum TaskStatusKind
{
    [JsonStringEnumMemberName("queued")]
    Queued,

    [JsonStringEnumMemberName("extracting")]
    Extracting,

    [JsonStringEnumMemberName("downloading")]
    Downloading,

    [JsonStringEnumMemberName("postprocessing")]
    PostProcessing,

    [JsonStringEnumMemberName("paused")]
    Paused,

    [JsonStringEnumMemberName("interrupted")]
    Interrupted,

    [JsonStringEnumMemberName("attention_needed")]
    AttentionNeeded,

    [JsonStringEnumMemberName("completed")]
    Completed,

    [JsonStringEnumMemberName("failed")]
    Failed,

    [JsonStringEnumMemberName("cancelled")]
    Cancelled,
}

[JsonConverter(typeof(JsonStringEnumConverter<TaskStreamKind>))]
public enum TaskStreamKind
{
    [JsonStringEnumMemberName("video")]
    Video,

    [JsonStringEnumMemberName("audio")]
    Audio,

    [JsonStringEnumMemberName("muxed")]
    Muxed,

    [JsonStringEnumMemberName("subtitle")]
    Subtitle,

    [JsonStringEnumMemberName("cover")]
    Cover,
}

[JsonConverter(typeof(JsonStringEnumConverter<TaskPostProcessKind>))]
public enum TaskPostProcessKind
{
    [JsonStringEnumMemberName("merging")]
    Merging,

    [JsonStringEnumMemberName("extracting_audio")]
    ExtractingAudio,

    [JsonStringEnumMemberName("embedding_subtitles")]
    EmbeddingSubtitles,

    [JsonStringEnumMemberName("converting_subtitles")]
    ConvertingSubtitles,

    [JsonStringEnumMemberName("embedding_thumbnail")]
    EmbeddingThumbnail,

    [JsonStringEnumMemberName("converting_thumbnail")]
    ConvertingThumbnail,

    [JsonStringEnumMemberName("embedding_metadata")]
    EmbeddingMetadata,

    [JsonStringEnumMemberName("clipping_precise")]
    ClippingPrecise,

    [JsonStringEnumMemberName("moving_files")]
    MovingFiles,
}

[JsonConverter(typeof(JsonStringEnumConverter<ArtifactKind>))]
public enum ArtifactKind
{
    [JsonStringEnumMemberName("primary_media")]
    PrimaryMedia,

    [JsonStringEnumMemberName("subtitle")]
    Subtitle,

    [JsonStringEnumMemberName("thumbnail")]
    Thumbnail,

    [JsonStringEnumMemberName("partial_temp")]
    PartialTemp,
}

public sealed record ArtifactManifestEntry(
    long? Id,
    string TaskId,
    ArtifactKind Kind,
    string FullPath,
    long SizeBytes,
    long? VolumeSerial,
    long? FileIndexHigh,
    long? FileIndexLow,
    bool ExistsOnDisk,
    DateTimeOffset RecordedAtUtc);

public sealed record TaskRecord(
    string Id,
    string Url,
    string NormalizedUrl,
    string Platform,
    string? VideoId,
    string Title,
    string? ChannelName,
    double? DurationSeconds,
    TaskStatusKind Status,
    string? StatusDetailCode,
    double ProgressRatio,
    double? SpeedBytesPerSec,
    int? EtaSeconds,
    long? DownloadedBytes,
    long? TotalBytes,
    string EffectiveIntentJson,
    string? ExecutionPlanJson,
    string? DiagnosisJson,
    string? FailureLogPath,
    long CreatedAtMs,
    long UpdatedAtMs,
    long? CompletedAtMs,
    IReadOnlyList<ArtifactManifestEntry> Artifacts,
    string? ThumbnailUrl = null,
    TaskStreamKind? ActiveStreamKind = null,
    int? ActiveStreamIndex = null,
    int? ActiveStreamTotal = null,
    TaskPostProcessKind? ActivePostProcessKind = null);

public sealed record TaskPageResult(
    IReadOnlyList<TaskRecord> Items,
    bool HasMore,
    long? NextCursorUpdatedAtMs,
    string? NextCursorId);

public sealed record NotificationRecord(
    long Id,
    string Severity,
    string MessageCode,
    IReadOnlyDictionary<string, string> Parameters,
    bool IsRead,
    DateTimeOffset CreatedAtUtc);

[JsonConverter(typeof(JsonStringEnumConverter<AccountPlatformKind>))]
public enum AccountPlatformKind
{
    [JsonStringEnumMemberName("youtube")]
    YouTube,

    [JsonStringEnumMemberName("x")]
    X,
}

public sealed record AccountProfileRecord(
    string ProfileId,
    AccountPlatformKind Platform,
    string Label,
    string DpapiFileName,
    bool SabrOnly,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);
