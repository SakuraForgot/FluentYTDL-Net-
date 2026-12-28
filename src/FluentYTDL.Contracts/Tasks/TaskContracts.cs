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

    [JsonStringEnumMemberName("normalizing_audio")]
    NormalizingAudio,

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

/// <summary>
/// Live progress of one video/audio stream. Streams may download one after another or side by side,
/// so each keeps its own numbers; <see cref="TaskRecord"/> carries the sums.
/// </summary>
public sealed record TaskStreamProgress(
    TaskStreamKind Kind,
    int? Index,
    long? DownloadedBytes,
    long? TotalBytes,
    bool TotalBytesIsEstimate,
    double Ratio,
    bool IsStarted,
    bool IsFinished);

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
    TaskPostProcessKind? ActivePostProcessKind = null,
    IReadOnlyList<TaskStreamProgress>? Streams = null,
    bool TotalBytesIsEstimate = false);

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

/// <param name="Id">Null deletes all notifications.</param>
public sealed record DeleteNotificationsRequest(long? Id = null);

[JsonConverter(typeof(JsonStringEnumConverter<AccountPlatformKind>))]
public enum AccountPlatformKind
{
    [JsonStringEnumMemberName("youtube")]
    YouTube,

    [JsonStringEnumMemberName("x")]
    X,
}

/// <summary>Where an account's cookies come from. Only <see cref="Browser"/> accounts can be renewed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AccountSourceKind>))]
public enum AccountSourceKind
{
    [JsonStringEnumMemberName("imported")]
    Imported,

    [JsonStringEnumMemberName("browser")]
    Browser,
}

[JsonConverter(typeof(JsonStringEnumConverter<AccountSessionState>))]
public enum AccountSessionState
{
    [JsonStringEnumMemberName("ready")]
    Ready,

    /// <summary>Being renewed right now. Never stored.</summary>
    [JsonStringEnumMemberName("refreshing")]
    Refreshing,

    /// <summary>The last renewal could not reach the site; the earlier cookies stay in use.</summary>
    [JsonStringEnumMemberName("stale")]
    Stale,

    [JsonStringEnumMemberName("sign_in_required")]
    SignInRequired,

    /// <summary>Imported cookies have no browser session behind them. Never stored.</summary>
    [JsonStringEnumMemberName("imported")]
    Imported,
}

/// <param name="Label">Name shown to the user. Follows <paramref name="DisplayName"/> until the user renames the account.</param>
/// <param name="ExternalIdHash">Hash of the platform's account id; finds an account that signs in again.</param>
/// <param name="BrowserProfileName">Private WebView2 profile that owns the session.</param>
/// <param name="LoginGeneration">Goes up at each sign-in. Switching or renewing leaves it alone, so parsed results stay cached.</param>
public sealed record AccountProfileRecord(
    string ProfileId,
    AccountPlatformKind Platform,
    string Label,
    string DpapiFileName,
    bool SabrOnly,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? DisplayName = null,
    string? Handle = null,
    string? AvatarDataUri = null,
    string? ExternalIdHash = null,
    AccountSourceKind Source = AccountSourceKind.Imported,
    string? BrowserProfileName = null,
    int LoginGeneration = 1,
    AccountSessionState SessionState = AccountSessionState.Ready,
    DateTimeOffset? LastRenewedAtUtc = null);
