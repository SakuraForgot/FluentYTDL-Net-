namespace FluentYTDL.Contracts.Diagnostics;

/// <summary>A named group of machine codes the backend can send to the UI, exported to TypeScript.</summary>
/// <param name="Name">C# group name (e.g. <c>PlanDiagnosticCodes</c>).</param>
/// <param name="TsConstName">TypeScript constant name (e.g. <c>PLAN_DIAGNOSTIC_CODES</c>).</param>
/// <param name="TsTypeName">TypeScript union type name derived from the constant (e.g. <c>PlanDiagnosticCode</c>).</param>
/// <param name="Codes">Ordinal-sorted, distinct codes.</param>
public sealed record ContractCodeGroup(string Name, string TsConstName, string TsTypeName, IReadOnlyList<string> Codes);

/// <summary>A code → parameter-name map, exported to TypeScript.</summary>
public sealed record ContractParameterMap(string Name, string TsConstName, IReadOnlyDictionary<string, string[]> Parameters);

/// <summary>
/// Single source of truth for every machine code the backend can send to the presentation layer.
/// The frontend must provide UI copy for each of them (enforced by a frontend lint against the
/// constants exported into <c>generated.ts</c>); backend guard tests keep this catalog in sync with
/// the code sites. All lists are ordinal-sorted and distinct so code generation stays deterministic.
/// </summary>
public static class ContractCodeCatalog
{
    /// <summary><c>IpcResponseEnvelope.ErrorCode</c> values produced by the Host dispatcher or the frontend bridge.</summary>
    public static class IpcErrors
    {
        public const string UnknownCommand = "unknown_command";
        public const string RequestCancelled = "request_cancelled";
        public const string CommandFailed = "ipc_command_failed";
        public const string InvalidUrl = "invalid_url";
        public const string SettingsBackupInvalid = "settings_backup_invalid";

        public const string PotDependencyInstallFailed = "pot_dependency_install_failed";
        public const string PotDependencyInstallTimeout = "pot_dependency_install_timeout";
        public const string PotHashMismatch = "pot_hash_mismatch";
        public const string PotHealthCheckFailed = "pot_health_check_failed";
        public const string PotMetadataInvalid = "pot_metadata_invalid";
        public const string PotPackageCorrupt = "pot_package_corrupt";
        public const string PotPackageIdentity = "pot_package_identity";
        public const string PotPackageIncomplete = "pot_package_incomplete";
        public const string PotPackagePath = "pot_package_path";
        public const string PotPluginConflict = "pot_plugin_conflict";
        public const string PotPluginIncompatible = "pot_plugin_incompatible";
        public const string PotPluginVersionMismatch = "pot_plugin_version_mismatch";
        public const string PotRuntimeIncompatible = "pot_runtime_incompatible";
        public const string PotRuntimeInvalid = "pot_runtime_invalid";
        public const string PotRuntimeMissing = "pot_runtime_missing";
        public const string PotVersionMismatch = "pot_version_mismatch";
        public const string PotYtDlpMissing = "pot_ytdlp_missing";

        public const string AppUpdateBusy = "app_update_busy";
        public const string AppUpdatePackageDamaged = "app_update_package_damaged";
        public const string AppUpdateRateLimited = "app_update_rate_limited";

        public const string ToolCheckFailed = "tool_check_failed";
        public const string ToolDownloadFailed = "tool_download_failed";
        public const string ToolInstallFailed = "tool_install_failed";

        // Synthesised by the frontend IPC bridge, never by the Host.
        public const string WebViewHostUnavailable = "webview_host_unavailable";
        public const string Timeout = "ipc_timeout";
    }

    /// <summary><c>NotificationRecord.MessageCode</c> values.</summary>
    public static class Notifications
    {
        public const string TaskCompleted = "task_completed";
        public const string TaskFailed = "task_failed";
        public const string TaskAttentionNeeded = "task_attention_needed";
        public const string QualityShelved = "quality_shelved";
        public const string AppUpdateAvailable = "app_update_available";
        public const string AppUpdateTakenBack = "app_update_taken_back";

        public const string ParamTitle = "title";
        public const string ParamTaskId = "taskId";
        public const string ParamDetail = "detail";
        public const string ParamCount = "count";
        public const string ParamVersion = "version";

        /// <summary>An <see cref="AppUpdate.AppUpdateFailureReason"/>.</summary>
        public const string ParamReason = "reason";
    }

    /// <summary>Host push topics (<c>HostPushEnvelope.Topic</c>) added alongside this catalog.</summary>
    public static class PushTopics
    {
        /// <summary>Payload: <see cref="Ipc.SystemAppearancePayload"/>.</summary>
        public const string SystemAccent = "system.accent";

        /// <summary>Payload: <see cref="Auth.AccountAuthStatus"/> of the platform whose accounts changed.</summary>
        public const string AccountsChanged = "accounts.changed";

        /// <summary>Payload: <see cref="Toolchain.ToolUpdatesSnapshot"/>.</summary>
        public const string ToolUpdatesChanged = "toolchain.updates_changed";

        /// <summary>Payload: <see cref="AppUpdate.AppUpdateState"/>.</summary>
        public const string AppUpdateChanged = "app_update.changed";
    }

    // ---- Plan diagnostics ---------------------------------------------------------------------

    /// <summary><c>ContainerResolution.ReasonCode</c> values (ContainerResolver ladder).</summary>
    public static readonly IReadOnlyList<string> ContainerReasonCodes = Sorted(
        "audio_multistream",
        "subtitle_ass_styling",
        "subtitle_container_unset",
        "subtitle_multi_lang",
        "subtitle_webm_incompatible");

    /// <summary>Prefix of the info diagnostic emitted when the container is upgraded: <c>container_upgraded_{reasonCode}</c>.</summary>
    public const string ContainerUpgradedDiagnosticPrefix = "container_upgraded_";

    private static readonly Dictionary<string, string[]> PlanDiagnosticParameterMap = new(StringComparer.Ordinal)
    {
        ["audio_descriptive_fallback_used"] = [],
        ["audio_multistream_single_language"] = [],
        ["codec_mp4_opus_compat"] = ["container"],
        ["codec_mp4_vp9_av1_compat"] = ["codec", "container"],
        ["codec_webm_aac_incompatible"] = ["container"],
        ["codec_webm_h26x_incompatible"] = ["codec", "container"],
        ["cover_only_disabled"] = [],
        ["degraded_stream_fallback_used"] = [],
        ["explicit_cover_missing"] = ["candidateId"],
        ["explicit_stream_missing"] = ["dimension", "formatId"],
        ["explicit_stream_requires_media"] = ["dimension"],
        ["explicit_subtitle_missing"] = ["trackId"],
        ["live_stream_not_supported"] = ["liveState"],
        ["no_video_streams_available"] = [],
        ["quality_best_obtainable"] = ["maxTier", "wantedTier"],
        ["quality_below_floor_blocked"] = ["floorTier", "maxAvailableTier"],
        ["quality_floor_deferred_until_facts"] = ["floorTier"],
        ["quality_restricted_hint"] = ["maxTier"],
        ["subtitle_asr_deferred_until_facts"] = [],
        ["subtitle_auto_translated_pot_off_429_risk"] = [],
        ["subtitle_delivery_target_unset"] = [],
        ["subtitle_lrc_external_only"] = [],
        ["subtitle_missed_languages"] = ["missed"],
    };

    /// <summary>
    /// <c>ExecutionPlan.BlockedReasonCode</c> values. All but <c>quality_below_floor</c> are also emitted as a
    /// blocked <c>PlanDiagnostic</c> with the same code.
    /// </summary>
    public static readonly IReadOnlyList<string> PlanBlockedReasonCodes = Sorted(
        "cover_only_disabled",
        "explicit_cover_missing",
        "explicit_stream_missing",
        "explicit_stream_requires_media",
        "explicit_subtitle_missing",
        "live_stream_not_supported",
        "no_video_streams_available",
        "quality_below_floor",
        "subtitle_delivery_target_unset");

    /// <summary>
    /// Parameter names per <c>PlanDiagnostic.Code</c> (including the generated <c>container_upgraded_*</c> codes,
    /// which carry <c>from</c>/<c>to</c>) plus blocked-reason-only codes (no parameters).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> PlanDiagnosticParameters = BuildPlanDiagnosticParameters();

    /// <summary>Every <c>PlanDiagnostic.Code</c> PlanResolver/ContainerResolver can emit, plus every <c>ExecutionPlan.BlockedReasonCode</c>.</summary>
    public static readonly IReadOnlyList<string> PlanDiagnosticCodes = Sorted([.. PlanDiagnosticParameters.Keys]);

    /// <summary><c>PlanDiagnostic.SuggestedActionCode</c> values.</summary>
    public static readonly IReadOnlyList<string> SuggestedActionCodes = Sorted(
        "enable_pot",
        "exit_guest_mode",
        "login_youtube",
        "relax_quality_floor",
        "switch_container_mkv");

    // ---- yt-dlp failure diagnosis ------------------------------------------------------------

    /// <summary>Fallback diagnosis code used when no rule matches (<c>error_rules.json</c> <c>fallbackCode</c>).</summary>
    public const string DiagnosisFallbackCode = "unknown";

    /// <summary>
    /// <c>DiagnosisResult.Code</c> values: every rule code in the embedded <c>error_rules.json</c> (ErrorRuleCatalog)
    /// plus the fallback. Also used as <c>TaskRecord.StatusDetailCode</c>, IPC <c>errorCode</c> and playlist stream
    /// <c>errorCode</c> when an extraction/download fails.
    /// </summary>
    public static readonly IReadOnlyList<string> DiagnosisCodes = Sorted(
        DiagnosisFallbackCode,
        "age_restricted",
        "already_downloaded",
        "bot_check_sign_in",
        "channel_unavailable",
        "connection_timeout",
        "cookie_expired",
        "cookie_file_invalid",
        "copyright_claimed",
        "disk_full",
        "dns_resolution_failed",
        "download_interrupted",
        "embed_only",
        "extractor_broken",
        "ffmpeg_failed",
        "ffmpeg_not_found",
        "file_incomplete",
        "file_missing",
        "filename_too_long",
        "format_unavailable",
        "fragment_retry",
        "geo_blocked",
        "http_403_forbidden",
        "http_404_not_found",
        "http_server_5xx",
        "input_filter_skipped",
        "js_runtime_missing",
        "livestream_ended",
        "livestream_not_started",
        "login_required",
        "members_only",
        "no_formats_found",
        "not_premiered_yet",
        "nsig_extraction_failed",
        "out_of_memory",
        "permission_denied",
        "playlist_unavailable",
        "pot_provider_unavailable",
        "pot_token_required",
        "private_video",
        "proxy_connect_failed",
        "rate_limited_429",
        "sabr_formats_skipped",
        "signature_extraction_failed",
        "socket_unavailable",
        "sponsorblock_unreachable",
        "ssl_cert_invalid",
        "ssl_eof",
        "subtitle_download_rate_limited",
        "subtitle_pot_required",
        "subtitles_no_language_match",
        "url_unsupported",
        "video_removed",
        "video_unavailable",
        "vr_eac_conversion_failed",
        "ytdlp_core_unavailable",
        "ytdlp_outdated");

    /// <summary><c>DiagnosisResult.ExtraNoteCodes</c> values (companion signals added by DiagnosticsEngine).</summary>
    public static readonly IReadOnlyList<string> DiagnosisNoteCodes = Sorted(
        "companion_js_runtime_missing",
        "companion_stale_toolchain",
        "companion_ytdlp_outdated",
        "guest_proxy_bot_wall",
        "guest_temp_mode_active");

    /// <summary><c>DiagnosisResult.FixActionCode</c> values (rule <c>fix</c> fields and DiagnosticsEngine overrides).</summary>
    public static readonly IReadOnlyList<string> FixActionCodes = Sorted(
        "change_download_dir",
        "enable_pot_provider",
        "exit_guest_mode",
        "extract_cookie",
        "install_js_runtime",
        "refresh_pot",
        "switch_proxy",
        "update_component");

    // ---- Notifications ----------------------------------------------------------------------

    /// <summary>Parameter names used by each <c>NotificationRecord.MessageCode</c>.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> NotificationParameters = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Notifications.AppUpdateAvailable] = SortedArray(Notifications.ParamVersion),
        [Notifications.AppUpdateTakenBack] = SortedArray(Notifications.ParamVersion, Notifications.ParamReason),
        [Notifications.QualityShelved] = SortedArray(Notifications.ParamCount),
        [Notifications.TaskAttentionNeeded] = SortedArray(Notifications.ParamTitle, Notifications.ParamTaskId, Notifications.ParamDetail),
        [Notifications.TaskCompleted] = SortedArray(Notifications.ParamTitle, Notifications.ParamTaskId, Notifications.ParamDetail),
        [Notifications.TaskFailed] = SortedArray(Notifications.ParamTitle, Notifications.ParamTaskId, Notifications.ParamDetail),
    };

    /// <summary>Every <c>NotificationRecord.MessageCode</c> the Host/Core can create.</summary>
    public static readonly IReadOnlyList<string> NotificationCodes = Sorted([.. NotificationParameters.Keys]);

    // ---- URL routing -------------------------------------------------------------------------

    /// <summary><c>ParsedUrlTarget.RejectionCode</c> values (UrlTargetParser).</summary>
    public static readonly IReadOnlyList<string> UrlRejectionCodes = Sorted(
        "contains_whitespace",
        "empty_input",
        "empty_search_query",
        IpcErrors.InvalidUrl,
        "invalid_search_prefix",
        "tco_invalid_shortlink",
        "tco_requires_expansion",
        "unsupported_platform",
        "x_bookmarks_unsupported",
        "x_community_unsupported",
        "x_explore_unsupported",
        "x_hashtag_unsupported",
        "x_list_unsupported",
        "x_moments_unsupported",
        "x_non_content_page",
        "x_profile_unsupported",
        "x_search_unsupported",
        "x_spaces_unsupported",
        "x_unknown_page",
        "yt_channel_tab_no_media",
        "yt_invalid_video_id",
        "yt_missing_list_id",
        "yt_missing_video_id",
        "yt_non_content_page",
        "yt_unrecognized_path");

    // ---- Tasks -------------------------------------------------------------------------------

    /// <summary>
    /// Prefix of a degraded-completion <c>StatusDetailCode</c>: <c>degraded:{postProcessWarningCode}[:{argument}]</c>.
    /// </summary>
    public const string DegradedStatusDetailPrefix = "degraded";

    /// <summary>
    /// The task waits because YouTube holds back a better picture. Also the reason of the download pause after
    /// several such tasks in a row (<see cref="GatekeeperReasonCodes"/>).
    /// </summary>
    public const string QualityRestricted = "quality_restricted";

    /// <summary>The task is from when a part of a video could be downloaded, which the app no longer does.</summary>
    public const string ClipNotSupported = "clip_not_supported";

    /// <summary>
    /// Task-specific <c>TaskRecord.StatusDetailCode</c> values. A status detail can additionally be any
    /// <see cref="PlanBlockedReasonCodes"/> value (plan blocked after resolving facts), any <see cref="DiagnosisCodes"/>
    /// value (extraction/download failed), or <c>degraded:{PostProcessWarningCode}[:{argument}]</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> TaskStatusDetailCodes = Sorted(
        "account_removed",
        "cancelled_by_user",
        ClipNotSupported,
        "cover_download_failed",
        DegradedStatusDetailPrefix,
        "direct_cover_fetch",
        "imported_from_v3",
        "interrupted_during_download",
        "interrupted_during_extract",
        "interrupted_during_postprocess",
        "paused_by_user",
        "plan_blocked",
        QualityRestricted,
        "resolving_facts",
        "switching_route",
        "unhandled_exception",
        "waiting_auto_retry");

    /// <summary>
    /// Post-processing warning codes (first segment after <c>degraded:</c> in a StatusDetailCode). Some carry a
    /// <c>:{argument}</c> suffix: <c>cover_below_5kb_rejected:{bytes}</c>, <c>subtitle_validation_warning:{fileName}</c>,
    /// <c>direct_cover_failed:{message}</c>, <c>atl_tag_failed:{message}</c>, <c>*_verification_failed_kept_original:{whatChanged}</c>, <c>tags_not_confirmed:{tags}</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> PostProcessWarningCodes = Sorted(
        "atl_save_returned_false",
        "atl_tag_failed",
        "atl_verification_failed_kept_original",
        "atomic_parsley_failed_kept_original",
        "atomic_parsley_missing",
        "atomic_parsley_verification_failed_kept_original",
        "cover_below_5kb_rejected",
        "cover_convert_failed_kept_original",
        "cover_not_confirmed",
        "direct_cover_failed",
        "ffmpeg_metadata_failed_kept_original",
        "ffmpeg_metadata_verification_failed_kept_original",
        "ffmpeg_missing_for_loudnorm",
        "ffmpeg_missing_for_metadata",
        "loudnorm_failed_kept_original",
        "parts_skipped",
        "shorter_than_expected",
        "subtitle_embed_unconfirmed_kept_external",
        "subtitle_validation_warning",
        "tags_not_confirmed");

    // ---- IPC ---------------------------------------------------------------------------------

    /// <summary>
    /// Literal IPC <c>errorCode</c> values. On failure the Host may also return any <see cref="UrlRejectionCodes"/>
    /// value (<c>extract.single</c>, <c>extract.playlist_stream</c>) or any <see cref="DiagnosisCodes"/> value
    /// (extraction failures; parameters <c>message</c>, <c>category</c>, <c>fixAction</c>).
    /// </summary>
    public static readonly IReadOnlyList<string> IpcErrorCodes = Sorted(
        IpcErrors.AppUpdateBusy,
        IpcErrors.AppUpdatePackageDamaged,
        IpcErrors.AppUpdateRateLimited,
        IpcErrors.CommandFailed,
        IpcErrors.InvalidUrl,
        IpcErrors.PotDependencyInstallFailed,
        IpcErrors.PotDependencyInstallTimeout,
        IpcErrors.PotHashMismatch,
        IpcErrors.PotHealthCheckFailed,
        IpcErrors.PotMetadataInvalid,
        IpcErrors.PotPackageCorrupt,
        IpcErrors.PotPackageIdentity,
        IpcErrors.PotPackageIncomplete,
        IpcErrors.PotPackagePath,
        IpcErrors.PotPluginConflict,
        IpcErrors.PotPluginIncompatible,
        IpcErrors.PotPluginVersionMismatch,
        IpcErrors.PotRuntimeIncompatible,
        IpcErrors.PotRuntimeInvalid,
        IpcErrors.PotRuntimeMissing,
        IpcErrors.PotVersionMismatch,
        IpcErrors.PotYtDlpMissing,
        IpcErrors.RequestCancelled,
        IpcErrors.SettingsBackupInvalid,
        IpcErrors.Timeout,
        IpcErrors.ToolCheckFailed,
        IpcErrors.ToolDownloadFailed,
        IpcErrors.ToolInstallFailed,
        IpcErrors.UnknownCommand,
        IpcErrors.WebViewHostUnavailable);

    /// <summary>Parameter names of each literal IPC error code (<c>IpcResponseEnvelope.ErrorParameters</c>).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> IpcErrorParameters = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [IpcErrors.AppUpdateBusy] = ["message"],
        [IpcErrors.AppUpdatePackageDamaged] = ["message"],
        [IpcErrors.AppUpdateRateLimited] = ["message"],
        [IpcErrors.CommandFailed] = ["message"],
        [IpcErrors.InvalidUrl] = [],
        [IpcErrors.SettingsBackupInvalid] = [],
        [IpcErrors.PotDependencyInstallFailed] = ["message"],
        [IpcErrors.PotDependencyInstallTimeout] = ["message"],
        [IpcErrors.PotHashMismatch] = ["message"],
        [IpcErrors.PotHealthCheckFailed] = ["message"],
        [IpcErrors.PotMetadataInvalid] = ["message"],
        [IpcErrors.PotPackageCorrupt] = ["message"],
        [IpcErrors.PotPackageIdentity] = ["message"],
        [IpcErrors.PotPackageIncomplete] = ["message"],
        [IpcErrors.PotPackagePath] = ["message"],
        [IpcErrors.PotPluginConflict] = ["message"],
        [IpcErrors.PotPluginIncompatible] = ["message"],
        [IpcErrors.PotPluginVersionMismatch] = ["message"],
        [IpcErrors.PotRuntimeIncompatible] = ["message"],
        [IpcErrors.PotRuntimeInvalid] = ["message"],
        [IpcErrors.PotRuntimeMissing] = ["message"],
        [IpcErrors.PotVersionMismatch] = ["message"],
        [IpcErrors.PotYtDlpMissing] = ["message"],
        [IpcErrors.RequestCancelled] = [],
        [IpcErrors.Timeout] = [],
        [IpcErrors.ToolCheckFailed] = ["message"],
        [IpcErrors.ToolDownloadFailed] = ["message"],
        [IpcErrors.ToolInstallFailed] = ["message"],
        [IpcErrors.UnknownCommand] = ["command"],
        [IpcErrors.WebViewHostUnavailable] = [],
    };

    /// <summary>Verification & runtime toolchain status codes displayed in components settings.</summary>
    public static readonly IReadOnlyList<string> ToolchainStatusCodes = Sorted(
        "deno_release_incompatible",
        "ffmpeg_ffprobe_missing",
        "ffmpeg_source_unconfirmed",
        "ffmpeg_third_party_build",
        "pot_healthy",
        "pot_missing",
        "pot_package_corrupt",
        "pot_package_incomplete",
        "pot_pending_apply",
        "pot_plugin_conflict",
        "pot_plugin_incompatible",
        "pot_runtime_incompatible",
        "pot_runtime_invalid",
        "pot_runtime_missing",
        "pot_server_stopped",
        "pot_version_mismatch",
        "tool_pending_apply",
        "toolchain_rate_limited");

    /// <summary>Parameter names attached to an IPC error whose code is a <see cref="DiagnosisCodes"/> value.</summary>
    public static readonly IReadOnlyList<string> IpcDiagnosisErrorParameters = Sorted("category", "extraNotes", "fixAction", "message");

    /// <summary>
    /// Literal <c>PlaylistStreamBatchPayload.ErrorCode</c> values. Extraction failures use a <see cref="DiagnosisCodes"/> value.
    /// </summary>
    public static readonly IReadOnlyList<string> PlaylistStreamErrorCodes = Sorted("cancelled");

    /// <summary><c>GatekeeperStatusDto.ReasonCode</c> values.</summary>
    public static readonly IReadOnlyList<string> GatekeeperReasonCodes = Sorted(QualityRestricted, "rate_limited_429");

    /// <summary><c>CookieImportResult.ErrorCode</c> values (AuthService).</summary>
    public static readonly IReadOnlyList<string> CookieImportErrorCodes = Sorted(
        "cookie_import_empty",
        "cookie_import_json_rejected",
        "cookie_import_missing_core_marker",
        "cookie_import_no_matching_rows",
        "dpapi_windows_required");

    /// <summary>What <c>CustomArgsValidationResult</c> says about an argument, as <c>{code}:{flag}</c>.</summary>
    public static readonly IReadOnlyList<string> CustomArgsWarningCodes = Sorted(
        "blocked_isolation_flag",
        "blocked_unsafe_flag",
        "managed_flag_warning");

    /// <summary>All code groups in export order.</summary>
    public static IReadOnlyList<ContractCodeGroup> Groups { get; } =
    [
        new(nameof(PlanDiagnosticCodes), "PLAN_DIAGNOSTIC_CODES", "PlanDiagnosticCode", PlanDiagnosticCodes),
        new(nameof(PlanBlockedReasonCodes), "PLAN_BLOCKED_REASON_CODES", "PlanBlockedReasonCode", PlanBlockedReasonCodes),
        new(nameof(ContainerReasonCodes), "CONTAINER_REASON_CODES", "ContainerReasonCode", ContainerReasonCodes),
        new(nameof(SuggestedActionCodes), "SUGGESTED_ACTION_CODES", "SuggestedActionCode", SuggestedActionCodes),
        new(nameof(DiagnosisCodes), "DIAGNOSIS_CODES", "DiagnosisCode", DiagnosisCodes),
        new(nameof(DiagnosisNoteCodes), "DIAGNOSIS_NOTE_CODES", "DiagnosisNoteCode", DiagnosisNoteCodes),
        new(nameof(FixActionCodes), "FIX_ACTION_CODES", "FixActionCode", FixActionCodes),
        new(nameof(NotificationCodes), "NOTIFICATION_CODES", "NotificationCode", NotificationCodes),
        new(nameof(UrlRejectionCodes), "URL_REJECTION_CODES", "UrlRejectionCode", UrlRejectionCodes),
        new(nameof(TaskStatusDetailCodes), "TASK_STATUS_DETAIL_CODES", "TaskStatusDetailCode", TaskStatusDetailCodes),
        new(nameof(PostProcessWarningCodes), "POST_PROCESS_WARNING_CODES", "PostProcessWarningCode", PostProcessWarningCodes),
        new(nameof(IpcErrorCodes), "IPC_ERROR_CODES", "IpcErrorCode", IpcErrorCodes),
        new(nameof(PlaylistStreamErrorCodes), "PLAYLIST_STREAM_ERROR_CODES", "PlaylistStreamErrorCode", PlaylistStreamErrorCodes),
        new(nameof(GatekeeperReasonCodes), "GATEKEEPER_REASON_CODES", "GatekeeperReasonCode", GatekeeperReasonCodes),
        new(nameof(CookieImportErrorCodes), "COOKIE_IMPORT_ERROR_CODES", "CookieImportErrorCode", CookieImportErrorCodes),
        new(nameof(ToolchainStatusCodes), "TOOLCHAIN_STATUS_CODES", "ToolchainStatusCode", ToolchainStatusCodes),
        new(nameof(CustomArgsWarningCodes), "CUSTOM_ARGS_WARNING_CODES", "CustomArgsWarningCode", CustomArgsWarningCodes),
    ];

    /// <summary>All parameter maps in export order.</summary>
    public static IReadOnlyList<ContractParameterMap> ParameterMaps { get; } =
    [
        new(nameof(PlanDiagnosticParameters), "PLAN_DIAGNOSTIC_PARAMETERS", PlanDiagnosticParameters),
        new(nameof(NotificationParameters), "NOTIFICATION_PARAMETERS", NotificationParameters),
        new(nameof(IpcErrorParameters), "IPC_ERROR_PARAMETERS", IpcErrorParameters),
    ];

    private static Dictionary<string, string[]> BuildPlanDiagnosticParameters()
    {
        Dictionary<string, string[]> map = new(StringComparer.Ordinal);
        foreach ((string code, string[] parameters) in PlanDiagnosticParameterMap)
        {
            map[code] = SortedArray(parameters);
        }

        foreach (string reason in ContainerReasonCodes)
        {
            map[ContainerUpgradedDiagnosticPrefix + reason] = SortedArray("from", "to");
        }

        foreach (string blocked in PlanBlockedReasonCodes)
        {
            map.TryAdd(blocked, []);
        }

        return map;
    }

    private static string[] SortedArray(params string[] values) =>
        [.. values.Distinct(StringComparer.Ordinal).OrderBy(v => v, StringComparer.Ordinal)];

    private static IReadOnlyList<string> Sorted(params string[] values) => SortedArray(values);
}
