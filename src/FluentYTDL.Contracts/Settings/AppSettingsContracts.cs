using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Planning;

namespace FluentYTDL.Contracts.Settings;

[JsonConverter(typeof(JsonStringEnumConverter<AppLanguageMode>))]
public enum AppLanguageMode
{
    [JsonStringEnumMemberName("auto")]
    Auto,

    [JsonStringEnumMemberName("zh-CN")]
    ZhCn,

    [JsonStringEnumMemberName("en-US")]
    EnUs,
}

[JsonConverter(typeof(JsonStringEnumConverter<AppThemeMode>))]
public enum AppThemeMode
{
    [JsonStringEnumMemberName("dark")]
    Dark,

    [JsonStringEnumMemberName("light")]
    Light,

    /// <summary>Follow the Windows app theme (<c>AppsUseLightTheme</c>); falls back to light when unreadable.</summary>
    [JsonStringEnumMemberName("system")]
    System,
}

[JsonConverter(typeof(JsonStringEnumConverter<AppBackdropKind>))]
public enum AppBackdropKind
{
    [JsonStringEnumMemberName("mica")]
    Mica,

    [JsonStringEnumMemberName("tabbed")]
    Tabbed,

    [JsonStringEnumMemberName("acrylic")]
    Acrylic,

    [JsonStringEnumMemberName("solid")]
    Solid,
}

[JsonConverter(typeof(JsonStringEnumConverter<WindowCloseBehavior>))]
public enum WindowCloseBehavior
{
    [JsonStringEnumMemberName("minimize_to_tray")]
    MinimizeToTray,

    [JsonStringEnumMemberName("exit")]
    Exit,
}

[JsonConverter(typeof(JsonStringEnumConverter<TaskDeletionPolicy>))]
public enum TaskDeletionPolicy
{
    [JsonStringEnumMemberName("always_ask")]
    AlwaysAsk,

    [JsonStringEnumMemberName("keep_files")]
    KeepFiles,

    [JsonStringEnumMemberName("delete_files")]
    DeleteFiles,
}

[JsonConverter(typeof(JsonStringEnumConverter<ClipboardActionMode>))]
public enum ClipboardActionMode
{
    [JsonStringEnumMemberName("prompt")]
    Prompt,

    [JsonStringEnumMemberName("quick_download")]
    QuickDownload,

    [JsonStringEnumMemberName("inspect")]
    Inspect,
}

[JsonConverter(typeof(JsonStringEnumConverter<ProxyModeKind>))]
public enum ProxyModeKind
{
    [JsonStringEnumMemberName("off")]
    Off,

    [JsonStringEnumMemberName("system")]
    System,

    [JsonStringEnumMemberName("http")]
    Http,

    [JsonStringEnumMemberName("socks5")]
    Socks5,
}

[JsonConverter(typeof(JsonStringEnumConverter<YtDlpChannelKind>))]
public enum YtDlpChannelKind
{
    [JsonStringEnumMemberName("sabr")]
    Sabr,

    [JsonStringEnumMemberName("stable")]
    Stable,

    [JsonStringEnumMemberName("nightly")]
    Nightly,

    [JsonStringEnumMemberName("master")]
    Master,
}

[JsonConverter(typeof(JsonStringEnumConverter<AppUpdateChannelKind>))]
public enum AppUpdateChannelKind
{
    [JsonStringEnumMemberName("stable")]
    Stable,

    [JsonStringEnumMemberName("pre")]
    Pre,
}

[JsonConverter(typeof(JsonStringEnumConverter<UiMaterialKind>))]
public enum UiMaterialKind
{
    [JsonStringEnumMemberName("fluent")]
    Fluent,

    [JsonStringEnumMemberName("liquid_glass")]
    LiquidGlass,
}

[JsonConverter(typeof(JsonStringEnumConverter<NavLayoutKind>))]
public enum NavLayoutKind
{
    [JsonStringEnumMemberName("bottom_dock")]
    BottomDock,

    [JsonStringEnumMemberName("left_rail")]
    LeftRail,
}

[JsonConverter(typeof(JsonStringEnumConverter<GlassTempoKind>))]
public enum GlassTempoKind
{
    [JsonStringEnumMemberName("default")]
    Default,

    [JsonStringEnumMemberName("quick")]
    Quick,
}

[JsonConverter(typeof(JsonStringEnumConverter<AmbientModeKind>))]
public enum AmbientModeKind
{
    [JsonStringEnumMemberName("aurora")]
    Aurora,

    [JsonStringEnumMemberName("cover_adaptive")]
    CoverAdaptive,

    [JsonStringEnumMemberName("minimal")]
    Minimal,
}

public sealed record CustomArgsValidationResult(
    IReadOnlyList<string> DiscoveryAcceptedTokens,
    IReadOnlyList<string> DiscoveryWarnings,
    IReadOnlyList<string> DownloadAcceptedTokens,
    IReadOnlyList<string> DownloadWarnings,
    string RedactedDiscoveryPreview,
    string RedactedDownloadPreview);

/// <summary>What to do with a video when YouTube holds back a better picture and no other route gets it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RestrictedQualityAction>))]
public enum RestrictedQualityAction
{
    [JsonStringEnumMemberName("shelve")]
    Shelve,

    [JsonStringEnumMemberName("download")]
    Download,
}

/// <summary>Kinds of metadata the user can leave out of files. Title, artist and date are always written.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OptionalMetadataKind>))]
public enum OptionalMetadataKind
{
    [JsonStringEnumMemberName("description")]
    Description,

    /// <summary>Keywords, categories and genre.</summary>
    [JsonStringEnumMemberName("keywords")]
    Keywords,

    /// <summary>The link to the video, also in the comment.</summary>
    [JsonStringEnumMemberName("source_link")]
    SourceLink,
}

public sealed record AppSettings(
    int SchemaVersion,
    AppLanguageMode Language,
    AppThemeMode Theme,
    AppBackdropKind Backdrop,
    WindowCloseBehavior CloseBehavior,
    TaskDeletionPolicy TaskDeletionPolicy,
    int FailedTaskRetentionDays,
    bool ClipboardMonitorEnabled,
    ClipboardActionMode ClipboardActionMode,
    string WelcomeGuideShownForVersion,
    bool DesktopShortcutEnabled,
    bool StartMenuShortcutEnabled,
    bool AddToolsToUserPath,
    ProxyModeKind ProxyMode,
    string ProxyAddress,
    int MaxConcurrentExtractions,
    int MaxConcurrentDownloads,
    int ConcurrentFragments,
    int RetryBudget,
    int? PerTaskRateLimitKiBps,
    AppUpdateChannelKind AppUpdateChannel,
    string? SkippedAppVersion,
    bool PotEnabled,
    bool TemporaryAnonymousMode,
    string CustomDiscoveryArgs,
    string CustomDownloadArgs,
    bool AllowUnsafeCustomArgs,
    GlobalDefaultsConfig DefaultPreset,
    // Optional with a default so settings.json written before this field existed still deserializes.
    bool DeveloperMode = false,
    UiMaterialKind UiMaterial = UiMaterialKind.Fluent,
    NavLayoutKind NavLayout = NavLayoutKind.BottomDock,
    GlassTempoKind GlassTempo = GlassTempoKind.Default,
    AmbientModeKind AmbientMode = AmbientModeKind.Aurora,
    bool AutoRenewAccounts = true,
    bool AutoDownloadOnPaste = false,
    // The yt-dlp core of the route without and with an account. Null: the app decides.
    YtDlpChannelKind? GuestCore = null,
    YtDlpChannelKind? AccountCore = null,
    RouteIdentityKind FirstRoute = RouteIdentityKind.Guest,
    bool SwitchRouteOnFailure = true,
    RestrictedQualityAction RestrictedQuality = RestrictedQualityAction.Shelve,
    bool SkipKnownVideos = true,
    bool NumberListItems = false,
    // Null: everything is written.
    IReadOnlyList<OptionalMetadataKind>? OmittedMetadata = null,
    // Null only in files from before presets had names.
    IReadOnlyList<DownloadPreset>? Presets = null,
    string? ActivePresetId = null)
{
    public static AppSettings CreateDefault(string defaultOutputDirectory) => new(
        SchemaVersion: 1,
        Language: AppLanguageMode.Auto,
        Theme: AppThemeMode.System,
        Backdrop: AppBackdropKind.Mica,
        CloseBehavior: WindowCloseBehavior.MinimizeToTray,
        TaskDeletionPolicy: TaskDeletionPolicy.AlwaysAsk,
        FailedTaskRetentionDays: 30,
        ClipboardMonitorEnabled: false,
        ClipboardActionMode: ClipboardActionMode.Prompt,
        WelcomeGuideShownForVersion: string.Empty,
        DesktopShortcutEnabled: false,
        StartMenuShortcutEnabled: false,
        AddToolsToUserPath: false,
        ProxyMode: ProxyModeKind.System,
        ProxyAddress: string.Empty,
        MaxConcurrentExtractions: 2,
        MaxConcurrentDownloads: 2,
        ConcurrentFragments: 4,
        RetryBudget: 10,
        PerTaskRateLimitKiBps: null,
        AppUpdateChannel: AppUpdateChannelKind.Stable,
        SkippedAppVersion: null,
        PotEnabled: true,
        TemporaryAnonymousMode: false,
        CustomDiscoveryArgs: string.Empty,
        CustomDownloadArgs: string.Empty,
        AllowUnsafeCustomArgs: false,
        DefaultPreset: GlobalDefaultsConfig.CreateDefault(defaultOutputDirectory),
        DeveloperMode: false,
        UiMaterial: UiMaterialKind.Fluent,
        NavLayout: NavLayoutKind.BottomDock,
        GlassTempo: GlassTempoKind.Default,
        AmbientMode: AmbientModeKind.Aurora,
        AutoRenewAccounts: true);
}
