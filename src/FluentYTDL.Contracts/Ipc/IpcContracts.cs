using System.Text.Json;
using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;

namespace FluentYTDL.Contracts.Ipc;

[JsonConverter(typeof(JsonStringEnumConverter<TaskLifecycleState>))]
public enum TaskLifecycleState
{
    [JsonStringEnumMemberName("queued")]
    Queued,

    [JsonStringEnumMemberName("running")]
    Running,

    [JsonStringEnumMemberName("pausing")]
    Pausing,

    [JsonStringEnumMemberName("paused")]
    Paused,

    [JsonStringEnumMemberName("cancelling")]
    Cancelling,

    [JsonStringEnumMemberName("completed")]
    Completed,

    [JsonStringEnumMemberName("failed")]
    Failed,

    [JsonStringEnumMemberName("cancelled")]
    Cancelled,

    [JsonStringEnumMemberName("needs_attention")]
    NeedsAttention,
}

[JsonConverter(typeof(JsonStringEnumConverter<TaskStage>))]
public enum TaskStage
{
    [JsonStringEnumMemberName("preparing")]
    Preparing,

    [JsonStringEnumMemberName("fetching")]
    Fetching,

    [JsonStringEnumMemberName("post_processing")]
    PostProcessing,

    [JsonStringEnumMemberName("verifying")]
    Verifying,

    [JsonStringEnumMemberName("committing")]
    Committing,

    [JsonStringEnumMemberName("done")]
    Done,
}

[JsonConverter(typeof(JsonStringEnumConverter<TaskBlockingReason>))]
public enum TaskBlockingReason
{
    [JsonStringEnumMemberName("none")]
    None,

    [JsonStringEnumMemberName("user_paused")]
    UserPaused,

    [JsonStringEnumMemberName("global_rate_limit")]
    GlobalRateLimit,

    [JsonStringEnumMemberName("auth_required")]
    AuthRequired,

    [JsonStringEnumMemberName("disk_error")]
    DiskError,

    [JsonStringEnumMemberName("quality_below_floor")]
    QualityBelowFloor,
}

public sealed record IpcRequestEnvelope(
    string RequestId,
    string Command,
    string? IdempotencyKey,
    string? WorkspaceId,
    JsonElement? Payload);

public sealed record IpcCancelEnvelope(
    string CancelRequestId);

public sealed record IpcResponseEnvelope(
    string RequestId,
    bool Ok,
    JsonElement? Data,
    string? ErrorCode,
    IReadOnlyDictionary<string, string>? ErrorParameters,
    long StateSeq);

public sealed record TaskProgressDelta(
    string TaskId,
    string RunId,
    double ProgressRatio,
    long DownloadedBytes,
    long? TotalBytes,
    double? SpeedBytesPerSec,
    int? EtaSeconds,
    TaskStage Stage);

public sealed record TaskSnapshotItem(
    string TaskId,
    string RunId,
    string Title,
    string CanonicalUrl,
    TaskLifecycleState State,
    TaskStage Stage,
    TaskBlockingReason BlockingReason,
    double ProgressRatio,
    string? OutputPath,
    string? ErrorCode,
    DateTimeOffset UpdatedAtUtc);

public sealed record WorkspaceSnapshotItem(
    string WorkspaceId,
    ParsedUrlTarget Target,
    CanonicalMedia? Media,
    ExecutionPlan? Plan,
    bool IsBusy);

public sealed record GatekeeperSnapshot(
    bool IsRateLimited,
    DateTimeOffset? CooldownUntilUtc,
    int AffectedTaskCount);

public sealed record AccountSnapshotItem(
    string AccountId,
    PlatformKind Platform,
    string DisplayLabel,
    bool IsActive,
    bool IsAnonymousMode,
    bool NeedsReauth,
    DateTimeOffset? ExpiresAtUtc);

public sealed record StateSnapshotEnvelope(
    long SnapshotSeq,
    IReadOnlyList<WorkspaceSnapshotItem> Workspaces,
    IReadOnlyList<TaskSnapshotItem> Tasks,
    GatekeeperSnapshot GatekeeperState,
    IReadOnlyList<AccountSnapshotItem> Accounts);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(TaskProgressBatchEvent), "task.progress_batch")]
[JsonDerivedType(typeof(TaskLifecycleChangedEvent), "task.lifecycle_changed")]
[JsonDerivedType(typeof(WorkspaceCatalogBatchEvent), "workspace.catalog_batch")]
[JsonDerivedType(typeof(WorkspaceMediaLoadedEvent), "workspace.media_loaded")]
[JsonDerivedType(typeof(WorkspacePlanUpdatedEvent), "workspace.plan_updated")]
[JsonDerivedType(typeof(GatekeeperStateChangedEvent), "gatekeeper.state_changed")]
public abstract record IpcEventEnvelope(long Seq);

public sealed record TaskProgressBatchEvent(
    long Seq,
    IReadOnlyList<TaskProgressDelta> Updates) : IpcEventEnvelope(Seq);

public sealed record TaskLifecycleChangedEvent(
    long Seq,
    TaskSnapshotItem Task) : IpcEventEnvelope(Seq);

public sealed record WorkspaceCatalogBatchEvent(
    long Seq,
    string WorkspaceId,
    IReadOnlyList<MediaSummary> Items,
    bool IsComplete,
    int? DeclaredTotalCount,
    string? PartialErrorCode) : IpcEventEnvelope(Seq);

public sealed record WorkspaceMediaLoadedEvent(
    long Seq,
    string WorkspaceId,
    CanonicalMedia Media) : IpcEventEnvelope(Seq);

public sealed record WorkspacePlanUpdatedEvent(
    long Seq,
    string WorkspaceId,
    ExecutionPlan Plan) : IpcEventEnvelope(Seq);

public sealed record GatekeeperStateChangedEvent(
    long Seq,
    GatekeeperSnapshot GatekeeperState) : IpcEventEnvelope(Seq);
