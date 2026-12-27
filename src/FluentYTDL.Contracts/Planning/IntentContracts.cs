using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Settings;

namespace FluentYTDL.Contracts.Planning;

[JsonConverter(typeof(JsonStringEnumConverter<DeliveryMode>))]
public enum DeliveryMode
{
    [JsonStringEnumMemberName("video_with_audio")]
    VideoWithAudio,

    [JsonStringEnumMemberName("video_only")]
    VideoOnly,

    [JsonStringEnumMemberName("audio_only")]
    AudioOnly,

    [JsonStringEnumMemberName("subtitle_only")]
    SubtitleOnly,

    [JsonStringEnumMemberName("cover_only")]
    CoverOnly,
}

[JsonConverter(typeof(JsonStringEnumConverter<AudioSelectionStrategy>))]
public enum AudioSelectionStrategy
{
    [JsonStringEnumMemberName("original_first")]
    OriginalFirst,

    [JsonStringEnumMemberName("language_first")]
    LanguageFirst,

    [JsonStringEnumMemberName("original_only")]
    OriginalOnly,
}

/// <summary>
/// Bitrate preference applied inside the same-language/role audio candidate pool:
/// Best = highest bitrate; Standard = highest bitrate at or below ~128 kbps (lowest when none qualifies);
/// Compact = lowest bitrate.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AudioQualityPreference>))]
public enum AudioQualityPreference
{
    [JsonStringEnumMemberName("best")]
    Best,

    [JsonStringEnumMemberName("standard")]
    Standard,

    [JsonStringEnumMemberName("compact")]
    Compact,
}

[JsonConverter(typeof(JsonStringEnumConverter<SubtitleSourcePolicy>))]
public enum SubtitleSourcePolicy
{
    [JsonStringEnumMemberName("manual_only")]
    ManualOnly,

    [JsonStringEnumMemberName("manual_and_asr")]
    ManualAndAsr,

    [JsonStringEnumMemberName("all")]
    All,
}

[JsonConverter(typeof(JsonStringEnumConverter<SubtitleOutputFormat>))]
public enum SubtitleOutputFormat
{
    [JsonStringEnumMemberName("srt")]
    Srt,

    [JsonStringEnumMemberName("ass")]
    Ass,

    [JsonStringEnumMemberName("vtt")]
    Vtt,

    [JsonStringEnumMemberName("lrc")]
    Lrc,

    [JsonStringEnumMemberName("original")]
    Original,
}

[JsonConverter(typeof(JsonStringEnumConverter<CoverOutputFormat>))]
public enum CoverOutputFormat
{
    [JsonStringEnumMemberName("jpg")]
    Jpg,

    [JsonStringEnumMemberName("png")]
    Png,

    [JsonStringEnumMemberName("webp")]
    Webp,

    [JsonStringEnumMemberName("original")]
    Original,
}

[JsonConverter(typeof(JsonStringEnumConverter<ContainerKind>))]
public enum ContainerKind
{
    [JsonStringEnumMemberName("auto")]
    Auto,

    [JsonStringEnumMemberName("mp4")]
    Mp4,

    [JsonStringEnumMemberName("mkv")]
    Mkv,

    [JsonStringEnumMemberName("webm")]
    Webm,

    [JsonStringEnumMemberName("mov")]
    Mov,
}

[JsonConverter(typeof(JsonStringEnumConverter<AudioExtractPreset>))]
public enum AudioExtractPreset
{
    [JsonStringEnumMemberName("best_original")]
    BestOriginal,

    [JsonStringEnumMemberName("mp3_320")]
    Mp3320,

    [JsonStringEnumMemberName("mp3_192")]
    Mp3192,

    [JsonStringEnumMemberName("mp3_v0")]
    Mp3V0,

    [JsonStringEnumMemberName("aac_256")]
    Aac256,

    [JsonStringEnumMemberName("flac")]
    Flac,

    [JsonStringEnumMemberName("opus_128")]
    Opus128,

    [JsonStringEnumMemberName("wav")]
    Wav,
}

[JsonConverter(typeof(JsonStringEnumConverter<ClipPrecisionMode>))]
public enum ClipPrecisionMode
{
    [JsonStringEnumMemberName("coarse")]
    Coarse,

    [JsonStringEnumMemberName("precise")]
    Precise,
}

[JsonConverter(typeof(JsonStringEnumConverter<BlindPlaylistExpandPolicy>))]
public enum BlindPlaylistExpandPolicy
{
    [JsonStringEnumMemberName("auto_within_threshold")]
    AutoWithinThreshold,

    [JsonStringEnumMemberName("always_inspect_list")]
    AlwaysInspectList,

    [JsonStringEnumMemberName("always_enqueue_all")]
    AlwaysEnqueueAll,
}

// === Polymorphic 4-State / 3-State Overrides ===

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(VideoSelectionInherit), "inherit")]
[JsonDerivedType(typeof(VideoSelectionDisabled), "disabled")]
[JsonDerivedType(typeof(VideoSelectionAuto), "auto")]
[JsonDerivedType(typeof(VideoSelectionExplicit), "explicit")]
public abstract record VideoSelectionOverride;
public sealed record VideoSelectionInherit : VideoSelectionOverride;
public sealed record VideoSelectionDisabled : VideoSelectionOverride;
public sealed record VideoSelectionAuto(
    int? MaxNominalTier = null,
    VideoCodecFamily? PreferredCodec = null,
    bool PreferHdr = false) : VideoSelectionOverride;
public sealed record VideoSelectionExplicit(
    string FormatId) : VideoSelectionOverride;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(AudioSelectionInherit), "inherit")]
[JsonDerivedType(typeof(AudioSelectionDisabled), "disabled")]
[JsonDerivedType(typeof(AudioSelectionAuto), "auto")]
[JsonDerivedType(typeof(AudioSelectionExplicit), "explicit")]
public abstract record AudioSelectionOverride;
public sealed record AudioSelectionInherit : AudioSelectionOverride;
public sealed record AudioSelectionDisabled : AudioSelectionOverride;
public sealed record AudioSelectionAuto(
    AudioSelectionStrategy Strategy,
    IReadOnlyList<string> PreferredLangs,
    bool AllowDescriptive = false,
    bool EnableMultistreams = false,
    AudioQualityPreference Quality = AudioQualityPreference.Best) : AudioSelectionOverride;
public sealed record AudioSelectionExplicit(
    IReadOnlyList<string> FormatIds,
    bool EnableMultistreams = false) : AudioSelectionOverride;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(SubtitleSelectionInherit), "inherit")]
[JsonDerivedType(typeof(SubtitleSelectionDisabled), "disabled")]
[JsonDerivedType(typeof(SubtitleSelectionAuto), "auto")]
[JsonDerivedType(typeof(SubtitleSelectionExplicit), "explicit")]
public abstract record SubtitleSelectionOverride;
public sealed record SubtitleSelectionInherit : SubtitleSelectionOverride;
public sealed record SubtitleSelectionDisabled : SubtitleSelectionOverride;
public sealed record SubtitleSelectionAuto(
    IReadOnlyList<string> PreferredLangs,
    SubtitleSourcePolicy SourcePolicy,
    int? MaxLanguages = null,
    SubtitleOutputFormat OutputFormat = SubtitleOutputFormat.Srt,
    bool Embed = true,
    bool KeepExternal = false) : SubtitleSelectionOverride;
public sealed record SubtitleSelectionExplicit(
    IReadOnlyList<string> TrackIds,
    SubtitleOutputFormat OutputFormat = SubtitleOutputFormat.Srt,
    bool Embed = true,
    bool KeepExternal = false) : SubtitleSelectionOverride;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(CoverSelectionInherit), "inherit")]
[JsonDerivedType(typeof(CoverSelectionDisabled), "disabled")]
[JsonDerivedType(typeof(CoverSelectionAuto), "auto")]
[JsonDerivedType(typeof(CoverSelectionExplicit), "explicit")]
public abstract record CoverSelectionOverride;
public sealed record CoverSelectionInherit : CoverSelectionOverride;
public sealed record CoverSelectionDisabled : CoverSelectionOverride;
public sealed record CoverSelectionAuto(
    CoverOutputFormat OutputFormat = CoverOutputFormat.Jpg,
    bool Embed = true,
    bool SaveExternal = false) : CoverSelectionOverride;
public sealed record CoverSelectionExplicit(
    string CandidateId,
    CoverOutputFormat OutputFormat = CoverOutputFormat.Jpg,
    bool Embed = true,
    bool SaveExternal = false) : CoverSelectionOverride;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(ClipSectionInherit), "inherit")]
[JsonDerivedType(typeof(ClipSectionDisabled), "disabled")]
[JsonDerivedType(typeof(ClipSectionExplicit), "explicit")]
public abstract record ClipSectionOverride;
public sealed record ClipSectionInherit : ClipSectionOverride;
public sealed record ClipSectionDisabled : ClipSectionOverride;
public sealed record ClipSectionExplicit(
    double StartSeconds,
    double EndSeconds,
    ClipPrecisionMode Mode = ClipPrecisionMode.Coarse) : ClipSectionOverride;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(DeliveryModeInherit), "inherit")]
[JsonDerivedType(typeof(DeliveryModeExplicit), "explicit")]
public abstract record DeliveryModeOverride;
public sealed record DeliveryModeInherit : DeliveryModeOverride;
public sealed record DeliveryModeExplicit(DeliveryMode Mode) : DeliveryModeOverride;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(ContainerInherit), "inherit")]
[JsonDerivedType(typeof(ContainerExplicit), "explicit")]
public abstract record ContainerOverride;
public sealed record ContainerInherit : ContainerOverride;
public sealed record ContainerExplicit(ContainerKind Value) : ContainerOverride;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(AudioExtractInherit), "inherit")]
[JsonDerivedType(typeof(AudioExtractExplicit), "explicit")]
public abstract record AudioExtractOverride;
public sealed record AudioExtractInherit : AudioExtractOverride;
public sealed record AudioExtractExplicit(AudioExtractPreset Preset) : AudioExtractOverride;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(StringSettingInherit), "inherit")]
[JsonDerivedType(typeof(StringSettingDisabled), "disabled")]
[JsonDerivedType(typeof(StringSettingExplicit), "explicit")]
public abstract record StringSettingOverride;
public sealed record StringSettingInherit : StringSettingOverride;
public sealed record StringSettingDisabled : StringSettingOverride;
public sealed record StringSettingExplicit(string Value) : StringSettingOverride;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(IntSettingInherit), "inherit")]
[JsonDerivedType(typeof(IntSettingDisabled), "disabled")]
[JsonDerivedType(typeof(IntSettingExplicit), "explicit")]
public abstract record IntSettingOverride;
public sealed record IntSettingInherit : IntSettingOverride;
public sealed record IntSettingDisabled : IntSettingOverride;
public sealed record IntSettingExplicit(int Value) : IntSettingOverride;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(BoolSettingInherit), "inherit")]
[JsonDerivedType(typeof(BoolSettingDisabled), "disabled")]
[JsonDerivedType(typeof(BoolSettingExplicit), "explicit")]
public abstract record BoolSettingOverride;
public sealed record BoolSettingInherit : BoolSettingOverride;
public sealed record BoolSettingDisabled : BoolSettingOverride;
public sealed record BoolSettingExplicit(bool Value) : BoolSettingOverride;

// === Intent Layers & Cascade ===

public sealed record IntentLayer(
    DeliveryModeOverride DeliveryMode,
    VideoSelectionOverride Video,
    AudioSelectionOverride Audio,
    SubtitleSelectionOverride Subtitles,
    CoverSelectionOverride Cover,
    ClipSectionOverride ClipSection,
    ContainerOverride PreferredContainer,
    AudioExtractOverride AudioExtract,
    StringSettingOverride OutputDirectory,
    StringSettingOverride FilenameTemplate,
    IntSettingOverride RateLimitKiBps,
    IntSettingOverride MinAcceptableNominalTier,
    BoolSettingOverride EmbedMetadata,
    BoolSettingOverride EmbedChapters,
    BoolSettingOverride LoudnessNormalize)
{
    public static IntentLayer Empty => new(
        new DeliveryModeInherit(),
        new VideoSelectionInherit(),
        new AudioSelectionInherit(),
        new SubtitleSelectionInherit(),
        new CoverSelectionInherit(),
        new ClipSectionInherit(),
        new ContainerInherit(),
        new AudioExtractInherit(),
        new StringSettingInherit(),
        new StringSettingInherit(),
        new IntSettingInherit(),
        new IntSettingInherit(),
        new BoolSettingInherit(),
        new BoolSettingInherit(),
        new BoolSettingInherit());
}

/// <summary>
/// The user's saved subtitle preferences. Kept separately from the on/off override so that
/// turning subtitles off does not lose the chosen languages and format.
/// </summary>
public sealed record SubtitlePreferences(
    IReadOnlyList<string> PreferredLangs,
    SubtitleSourcePolicy SourcePolicy,
    int? MaxLanguages = null,
    SubtitleOutputFormat OutputFormat = SubtitleOutputFormat.Srt,
    bool Embed = true,
    bool KeepExternal = false)
{
    public SubtitleSelectionAuto ToAutoOverride() =>
        new(PreferredLangs, SourcePolicy, MaxLanguages, OutputFormat, Embed, KeepExternal);
}

public sealed record BlindPlaylistExpandSettings(
    BlindPlaylistExpandPolicy Policy,
    int AutoThreshold = 50,
    int HardMaxItems = 500);

public sealed record GlobalDefaultsConfig(
    DeliveryMode DeliveryMode,
    VideoSelectionOverride Video,
    AudioSelectionOverride Audio,
    SubtitleSelectionOverride Subtitles,
    SubtitlePreferences SubtitleDefaults,
    CoverSelectionOverride Cover,
    ContainerKind PreferredContainer,
    AudioExtractPreset AudioExtractPreset,
    string OutputDirectory,
    string FilenameTemplate,
    int? RateLimitKiBps,
    int? MinAcceptableNominalTier,
    bool EmbedMetadata,
    bool EmbedChapters,
    bool LoudnessNormalize,
    BlindPlaylistExpandSettings BlindPlaylistExpand)
{
    // Defaults (user-confirmed 2026-11-19, matching the legacy app):
    // - subtitles off; SubtitleDefaults keeps the preferred languages/format so that
    //   switching subtitles on (globally or per workspace) starts from the user's choices;
    //   (SubtitleDefaults.ToAutoOverride() yields the override to apply);
    // - cover embedded;
    // - container Auto = lossless merge choice (mp4+m4a -> mp4, webm+webm -> webm, else mkv),
    //   the user may pin a container explicitly.

    public static GlobalDefaultsConfig CreateDefault(string outputDirectory) => new(
        DeliveryMode.VideoWithAudio,
        new VideoSelectionAuto(MaxNominalTier: null, PreferredCodec: null, PreferHdr: false),
        new AudioSelectionAuto(
            Strategy: AudioSelectionStrategy.OriginalFirst,
            PreferredLangs: ["zh-Hans", "en"],
            AllowDescriptive: false,
            EnableMultistreams: false,
            Quality: AudioQualityPreference.Best),
        new SubtitleSelectionDisabled(),
        new SubtitlePreferences(
            PreferredLangs: ["zh-Hans", "en"],
            SourcePolicy: SubtitleSourcePolicy.ManualAndAsr,
            MaxLanguages: null,
            OutputFormat: SubtitleOutputFormat.Srt,
            Embed: true,
            KeepExternal: false),
        new CoverSelectionAuto(
            OutputFormat: CoverOutputFormat.Jpg,
            Embed: true,
            SaveExternal: false),
        ContainerKind.Auto,
        AudioExtractPreset.BestOriginal,
        outputDirectory,
        "%(title)s [%(id)s].%(ext)s",
        RateLimitKiBps: null,
        MinAcceptableNominalTier: null,
        EmbedMetadata: true,
        EmbedChapters: true,
        LoudnessNormalize: false,
        new BlindPlaylistExpandSettings(BlindPlaylistExpandPolicy.AutoWithinThreshold, 50, 500));
}

[JsonConverter(typeof(JsonStringEnumConverter<RouteIdentityKind>))]
public enum RouteIdentityKind
{
    [JsonStringEnumMemberName("guest")]
    Guest,

    [JsonStringEnumMemberName("account")]
    Account,
}

/// <summary>The route settings as they were when the task was created. Later changes only reach new tasks.</summary>
/// <param name="SwitchOnFailure">Try the other identity when the first one fails. Without it, the other one is never used.</param>
public sealed record TaskRoutePlan(
    YtDlpChannelKind? GuestCore = null,
    YtDlpChannelKind? AccountCore = null,
    RouteIdentityKind First = RouteIdentityKind.Guest,
    bool SwitchOnFailure = true);

/// <param name="ForceGuestMode">The identity the task uses: visitor, account, or not decided yet.</param>
/// <param name="YtDlpCore">The core the task uses, once known. Reading, downloading and resuming all keep it.</param>
public sealed record EffectiveIntent(
    DeliveryMode DeliveryMode,
    VideoSelectionOverride Video,
    AudioSelectionOverride Audio,
    SubtitleSelectionOverride Subtitles,
    CoverSelectionOverride Cover,
    ClipSectionOverride ClipSection,
    ContainerKind PreferredContainer,
    AudioExtractPreset AudioExtractPreset,
    string OutputDirectory,
    string FilenameTemplate,
    int? RateLimitKiBps,
    int? MinAcceptableNominalTier,
    bool EmbedMetadata,
    bool EmbedChapters,
    bool LoudnessNormalize,
    bool? ForceGuestMode = null,
    string? AccountProfileId = null,
    TaskRoutePlan? Route = null,
    YtDlpChannelKind? YtDlpCore = null,
    // The user chose to download this task although YouTube holds back a better picture.
    bool AcceptRestrictedQuality = false);

public sealed record RuntimeCapabilities(
    bool PotEnabled,
    bool IsAnonymousMode,
    bool AccountSabrRestricted,
    bool HasAccountCredential,
    int ConcurrentFragments = 4,
    int Retries = 10,
    bool PotReady = true);
