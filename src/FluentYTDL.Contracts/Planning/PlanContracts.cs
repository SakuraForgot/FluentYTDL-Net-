using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Media;

namespace FluentYTDL.Contracts.Planning;

[JsonConverter(typeof(JsonStringEnumConverter<PlanDiagnosticSeverity>))]
public enum PlanDiagnosticSeverity
{
    [JsonStringEnumMemberName("info")]
    Info,

    [JsonStringEnumMemberName("warning")]
    Warning,

    [JsonStringEnumMemberName("restricted")]
    Restricted,

    [JsonStringEnumMemberName("blocked")]
    Blocked,
}

public sealed record PlanDiagnostic(
    string Code,
    PlanDiagnosticSeverity Severity,
    IReadOnlyDictionary<string, string> Parameters,
    string? SuggestedActionCode = null);

[JsonConverter(typeof(JsonStringEnumConverter<ActionOwner>))]
public enum ActionOwner
{
    [JsonStringEnumMemberName("none")]
    None,

    [JsonStringEnumMemberName("yt_dlp_native")]
    YtDlpNative,

    [JsonStringEnumMemberName("app_atomic_parsley")]
    AppAtomicParsley,

    [JsonStringEnumMemberName("app_ffmpeg_metadata")]
    AppFfmpegMetadata,

    [JsonStringEnumMemberName("app_ffmpeg_loudnorm")]
    AppFfmpegLoudnorm,

    [JsonStringEnumMemberName("app_atl_net")]
    AppAtlNet,

    [JsonStringEnumMemberName("app_direct_http")]
    AppDirectHttp,

    [JsonStringEnumMemberName("app_staging_verifier")]
    AppStagingVerifier,
}

public sealed record PostProcessStepPlan(
    string StepKey,
    ActionOwner Owner,
    string TargetScope);

[JsonConverter(typeof(JsonStringEnumConverter<PlanFactsState>))]
public enum PlanFactsState
{
    [JsonStringEnumMemberName("resolved_from_canonical")]
    ResolvedFromCanonical,

    [JsonStringEnumMemberName("deferred_blind_preset")]
    DeferredBlindPreset,
}

public sealed record ContainerResolution(
    string? RequestedContainer,
    string? ResolvedContainer,
    string? ResolvedAudioFormat,
    string? ResolvedExtension,
    bool Overridden,
    string? ReasonCode,
    bool NeedsAudioMultistreams);

public sealed record VideoPlan(
    bool Enabled,
    string? SelectedFormatId,
    int? TargetNominalTier,
    int? SelectedNominalTier,
    string? SelectedCodecLabel,
    DynamicRangeKind? DynamicRange);

public sealed record AudioRankingEntry(
    string FormatId,
    string LanguageCode,
    AudioTrackRole Role,
    long Score);

public sealed record AudioPlan(
    bool Enabled,
    IReadOnlyList<string> SelectedFormatIds,
    AudioSelectionStrategy Strategy,
    bool UseMultistreams,
    IReadOnlyList<AudioRankingEntry> AudioRankingPreview);

[JsonConverter(typeof(JsonStringEnumConverter<SubtitleResolutionMode>))]
public enum SubtitleResolutionMode
{
    [JsonStringEnumMemberName("disabled")]
    Disabled,

    [JsonStringEnumMemberName("exact_tracks")]
    ExactTracks,

    [JsonStringEnumMemberName("pattern_fallback")]
    PatternFallback,

    [JsonStringEnumMemberName("no_match")]
    NoMatch,
}

public sealed record SubtitlePlan(
    bool Enabled,
    SubtitleResolutionMode ResolutionMode,
    IReadOnlyList<string> SelectedTrackIds,
    IReadOnlyList<string> SubLangsArgs,
    IReadOnlyList<string> MissedLanguagePrefs,
    SubtitleOutputFormat OutputFormat,
    bool Embed,
    bool KeepExternal);

public sealed record CoverPlan(
    bool Enabled,
    string? SelectedCandidateId,
    string? CandidateUrl,
    CoverOutputFormat OutputFormat,
    bool Embed,
    bool SaveExternal,
    bool FetchSelectedCandidateDirectly = false);

public sealed record ClipPlan(
    bool Enabled,
    double? StartSeconds,
    double? EndSeconds,
    ClipPrecisionMode? Mode,
    string? DownloadSectionsArg,
    bool ForceKeyframesAtCuts,
    bool RequiresGlobalPreciseSlot);

/// <summary>What proves that YouTube holds back a better picture than the one that can be downloaded.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QualityRestrictionKind>))]
public enum QualityRestrictionKind
{
    /// <summary>yt-dlp listed better formats that need a verification token it did not get.</summary>
    [JsonStringEnumMemberName("missing_pot")]
    MissingPot,

    /// <summary>yt-dlp reported that YouTube only offers SABR streams.</summary>
    [JsonStringEnumMemberName("sabr_forced")]
    SabrForced,
}

/// <param name="Restriction">Set when a better picture was asked for and is provably held back. A low quality alone is no proof.</param>
public sealed record QualityCheckResult(
    int? TargetNominalTier,
    int? MaxAvailableNominalTier,
    int? MinAcceptableFloorTier,
    bool PassedFloor,
    QualityRestrictionKind? Restriction = null);

public sealed record YtDlpCliSpec(
    bool SkipDownload,
    string? FormatExpression,
    IReadOnlyList<string> FormatSortArgs,
    string? MergeOutputFormat,
    bool AudioMultistreams,
    bool ExtractAudio,
    string? AudioFormat,
    string? AudioQuality,
    bool WriteSub,
    bool WriteAutoSub,
    IReadOnlyList<string> SubLangs,
    bool EmbedSubs,
    string? ConvertSubs,
    bool WriteThumbnail,
    string? ConvertThumbnails,
    bool EmbedChapters,
    bool NoEmbedMetadata,
    bool NoEmbedInfoJson,
    string? DownloadSections,
    bool ForceKeyframesAtCuts,
    string? RateLimitArg);

public sealed record PlanReceipt(
    bool IsExecutable,
    bool RequiresFactsBeforeExecution,
    PlanFactsState FactsState,
    DeliveryMode DeliveryMode,
    string? PrimaryVideoLabel,
    string? PrimaryAudioLabel,
    string? ResolvedExtension,
    int SubtitleCount,
    bool EmbedSubtitles,
    bool SaveExternalSubtitles,
    bool EmbedCover,
    bool SaveExternalCover,
    bool IsClipEnabled,
    IReadOnlyList<PlanDiagnostic> WarningsAndBlocks);

/// <summary>
/// <para><see cref="IsExecutable"/> says whether the intent has no blocking problem.</para>
/// <para><see cref="RequiresFactsBeforeExecution"/> is true for blind-preset plans (no <c>CanonicalMedia</c>):
/// such a plan is a preview only. The executor must fetch the media facts (<c>yt-dlp -J</c>) and call
/// <c>ResolvePlan</c> again before downloading, so the quality floor, exact subtitle tracks and the
/// nominal-tier cap are enforced against real streams.</para>
/// </summary>
public sealed record ExecutionPlan(
    bool IsExecutable,
    bool RequiresFactsBeforeExecution,
    string? BlockedReasonCode,
    PlanFactsState FactsState,
    DeliveryMode DeliveryMode,
    ContainerResolution Container,
    VideoPlan Video,
    AudioPlan Audio,
    SubtitlePlan Subtitles,
    CoverPlan Cover,
    ClipPlan Clip,
    QualityCheckResult QualityCheck,
    YtDlpCliSpec CliSpec,
    IReadOnlyList<PostProcessStepPlan> PostProcessSteps,
    IReadOnlyList<PlanDiagnostic> Diagnostics,
    PlanReceipt Receipt);
