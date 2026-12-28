using System.Text.Json.Serialization;
using System.Text.Json;
using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Contracts.Toolchain;

namespace FluentYTDL.Contracts.Ipc;

public sealed record GatekeeperStatusDto(
    bool PausedByRateLimit,
    string? ReasonCode,
    DateTimeOffset? TrippedAtUtc);

public sealed record AppBootstrapSnapshot(
    string AppVersion,
    string AppRoot,
    string DataRoot,
    string DefaultDownloadDir,
    string EffectiveLanguage,
    bool IsWindowMaximized,
    string WindowRoute,
    AppSettings Settings,
    CustomArgsValidationResult CustomArgsValidation,
    AccountAuthStatus YoutubeAuth,
    AccountAuthStatus XAuth,
    GatekeeperStatusDto Gatekeeper,
    IReadOnlyList<ToolStatusRecord> Tools,
    PotDiagnosticStatus? PotStatus,
    TaskPageResult InitialTasks,
    IReadOnlyList<NotificationRecord> Notifications,
    IReadOnlyList<TraceLogEntry> RecentLogs,
    bool DesktopShortcutExists,
    bool StartMenuShortcutExists,
    bool ToolsInUserPath,
    // Windows accent colour as "#RRGGBB" (null when it cannot be read) and the Windows app theme.
    string? SystemAccentColor,
    bool SystemPrefersDark);

/// <summary>
/// Payload of the <c>system.accent</c> push topic, sent when the Windows accent colour or app theme changes.
/// <see cref="AccentColor"/> is "#RRGGBB" or null when it cannot be read.
/// </summary>
public sealed record SystemAppearancePayload(
    string? AccentColor,
    bool PrefersDark);

public sealed record ParseInputRequest(string RawInput);

public sealed record ExtractSingleRequest(
    string Url,
    bool BypassCache = false,
    IntentLayer? PresetOverride = null,
    IntentLayer? ItemOverride = null);

public sealed record ExtractSingleResponse(
    ParsedUrlTarget Target,
    CanonicalMedia Media,
    EffectiveIntent Intent,
    ExecutionPlan Plan);

public sealed record ResolvePlanRequest(
    CanonicalMedia? Media,
    GlobalDefaultsConfig? BaseConfig = null,
    IntentLayer? PresetOverride = null,
    IntentLayer? BatchOverride = null,
    IntentLayer? ItemOverride = null);

public sealed record ResolvePlanResponse(
    EffectiveIntent Intent,
    ExecutionPlan Plan);

public sealed record StartPlaylistStreamRequest(
    string Url,
    string StreamId,
    bool BypassCache = false);

public sealed record PlaylistStreamBatchPayload(
    string StreamId,
    IReadOnlyList<MediaSummary> Items,
    bool IsComplete,
    int TotalSoFar,
    string? ErrorCode,
    string? ErrorMessage,
    string? PlaylistTitle = null,
    string? PlaylistUploader = null,
    IReadOnlyList<RouteFailure>? RouteFailures = null);

public sealed record PlaylistStreamSummary(
    string StreamId,
    int TotalItems,
    bool Cancelled);

public sealed record ProbeThumbnailsRequest(
    IReadOnlyList<ThumbnailCandidate> Candidates,
    string? MediaId = null);

public sealed record ProbeThumbnailsResponse(
    IReadOnlyList<ThumbnailCandidate> Candidates);

public sealed record EnqueueSingleRequest(
    ParsedUrlTarget Target,
    CanonicalMedia? Media,
    IntentLayer? PresetOverride = null,
    IntentLayer? BatchOverride = null,
    IntentLayer? ItemOverride = null);

public sealed record EnqueueBatchItem(
    ParsedUrlTarget Target,
    CanonicalMedia? Media = null,
    IntentLayer? ItemOverride = null,
    MediaSummary? Summary = null);

public sealed record EnqueueBatchRequest(
    IReadOnlyList<EnqueueBatchItem> Items,
    IntentLayer? BatchOverride = null);

public sealed record EnqueueBatchResponse(
    IReadOnlyList<TaskRecord> Tasks);

public sealed record QueryTasksRequest(
    TaskStatusKind? StatusFilter = null,
    string? SearchQuery = null,
    int Limit = 100);

public sealed record TaskControlRequest(
    string TaskId,
    string Action,
    bool DeleteFiles = false);

public sealed record TaskControlResponse(
    bool Accepted,
    TaskRecord? UpdatedTask = null,
    int DeletedFiles = 0,
    string? ErrorMessage = null);

public sealed record UpdateSettingsRequest(
    AppSettings Settings,
    bool? DesktopShortcutEnabled = null,
    bool? StartMenuShortcutEnabled = null,
    bool? ToolsInUserPath = null);

public sealed record UpdateSettingsResponse(
    AppSettings Settings,
    CustomArgsValidationResult CustomArgsValidation,
    bool DesktopShortcutExists,
    bool StartMenuShortcutExists,
    bool ToolsInUserPath);

public sealed record ValidateCustomArgsRequest(
    string DiscoveryArgs,
    string DownloadArgs);

/// <param name="ProfileId">Account to sign in again; null adds an account.</param>
public sealed record OpenInteractiveAuthRequest(
    AccountPlatformKind Platform,
    string? ProfileId = null);

public sealed record ImportCookieTextRequest(
    AccountPlatformKind Platform,
    string AccountLabel,
    string CookieText,
    string? ProfileId = null);

public sealed record SwitchAccountProfileRequest(
    AccountPlatformKind Platform,
    string ProfileId);

public sealed record RenewAccountProfileRequest(
    AccountPlatformKind Platform,
    string ProfileId);

public sealed record DeleteAccountProfileRequest(
    AccountPlatformKind Platform,
    string ProfileId);

public sealed record RenameAccountProfileRequest(
    AccountPlatformKind Platform,
    string ProfileId,
    string Label);

public sealed record ToggleSabrFlagRequest(
    AccountPlatformKind Platform,
    string ProfileId,
    bool SabrOnly);

/// <summary>What the user chose in the sign-in window instead of signing in.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AccountSignInNextStep>))]
public enum AccountSignInNextStep
{
    [JsonStringEnumMemberName("import_cookies")]
    ImportCookies,

    [JsonStringEnumMemberName("proxy_settings")]
    ProxySettings,
}

public sealed record AuthOperationResponse(
    AccountAuthStatus Status,
    CookieImportResult? ImportResult = null,
    AccountSignInNextStep? NextStep = null);

public sealed record PickFileSystemRequest(
    string Mode,
    string? Title = null,
    string? InitialDirectory = null,
    string? Filter = null,
    string? DefaultFileName = null);

public sealed record PickFileSystemResponse(
    bool Cancelled,
    string? SelectedPath);

public sealed record CheckToolUpdateRequest(
    YtDlpChannelKind Channel = YtDlpChannelKind.Stable,
    bool ForceRefresh = false,
    ExternalToolKind? ToolKind = null);

public sealed record ApplyOnlineYtDlpUpdateRequest(
    YtDlpChannelKind Channel = YtDlpChannelKind.Stable,
    string? DownloadUrl = null,
    ExternalToolKind? ToolKind = null,
    string? ExpectedSha256 = null);

/// <param name="Channel">Which yt-dlp core the file replaces; not read for other tools.</param>
public sealed record ImportLocalToolRequest(
    ExternalToolKind ToolKind,
    string FilePath,
    YtDlpChannelKind Channel = YtDlpChannelKind.Stable);

public sealed record InspectMediaFileRequest(string FilePath);

public sealed record ExportMediaReportRequest(
    string MediaFilePath,
    string OutputJsonPath);

public sealed record ExportBugBundleRequest(
    string OutputZipPath,
    string? FocusTaskId = null);

public sealed record ExportPathResponse(string OutputPath);

public sealed record ImportLegacyDataRequest(
    string? ConfigJsonPath,
    string? LegacyDbPath);

public sealed record LegacyImportResult(
    bool ImportedSettings,
    IReadOnlyList<string> IgnoredLegacyKeys,
    int ImportedTaskCount,
    int SkippedTaskCount,
    AppSettings Settings);

/// <param name="Route">"notifications" or "inspector" opens its own window; "tasks" shows the task list in the main window.</param>
public sealed record OpenDetachedWindowRequest(string Route);

/// <param name="Path">Null when the dropped thing is not a file on this computer.</param>
public sealed record DroppedFileResponse(string? Path);

public sealed record WindowStatePayload(bool IsMaximized, bool IsActive);

public sealed record TitlebarSlotRect(
    double X,
    double Y,
    double Width,
    double Height);

public sealed record TitlebarRectsPayload(
    double Dpr,
    TitlebarSlotRect? CaptionSlot);

/// <summary>How dark (0 to 1) the page is behind a modal dialog.</summary>
public sealed record PageDimPayload(double Amount);

public sealed record WindowActionPayload(string Action);

public sealed record ExternalUrlNotificationPayload(
    IReadOnlyList<string> Urls,
    string Source);

public sealed record HostPushEnvelope(
    string Topic,
    long Seq,
    JsonElement Data);
