using System.Text.Json;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Planning;

namespace FluentYTDL.Core.Tests;

public sealed class ContainerAndPlanResolverTests
{
    // Subtitles are off by default; these scenarios exercise the subtitle paths explicitly.
    private static GlobalDefaultsConfig WithSubtitlesOn(GlobalDefaultsConfig global) =>
        global with { Subtitles = global.SubtitleDefaults.ToAutoOverride() };

    private static CanonicalMedia LoadMedia(string fixtureName, bool sabrStderr = false)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureName);
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        return CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "yt:test", sabrDetectedInStderr: sabrStderr);
    }

    [Fact]
    public void ContainerLadder_UpgradesMp4ToMkvWithExplicitReasonCodes()
    {
        ContainerResolution multiAudio = ContainerResolver.Resolve(
            audioOnly: false,
            userContainer: ContainerKind.Mp4,
            videoExt: "mp4",
            audioExt: "m4a",
            embedSubtitles: false,
            subtitleLangCount: 0,
            audioTrackCount: 2,
            audioMultistreamsRequested: true,
            audioExtractPreset: AudioExtractPreset.Mp3320);

        Assert.Equal("mkv", multiAudio.ResolvedContainer);
        Assert.True(multiAudio.Overridden);
        Assert.Equal("audio_multistream", multiAudio.ReasonCode);

        ContainerResolution multiSub = ContainerResolver.Resolve(
            audioOnly: false,
            userContainer: ContainerKind.Mp4,
            videoExt: "mp4",
            audioExt: "m4a",
            embedSubtitles: true,
            subtitleLangCount: 2,
            audioTrackCount: 1,
            audioMultistreamsRequested: false,
            audioExtractPreset: AudioExtractPreset.Mp3320);

        Assert.Equal("mkv", multiSub.ResolvedContainer);
        Assert.True(multiSub.Overridden);
        Assert.Equal("subtitle_multi_lang", multiSub.ReasonCode);

        // Blind Auto with no stream ext keeps ResolvedContainer null rather than inventing mkv
        ContainerResolution blindUnset = ContainerResolver.Resolve(
            audioOnly: false,
            userContainer: ContainerKind.Auto,
            videoExt: null,
            audioExt: null,
            embedSubtitles: false,
            subtitleLangCount: 0,
            audioTrackCount: 1,
            audioMultistreamsRequested: false,
            audioExtractPreset: AudioExtractPreset.Mp3320);
        Assert.Null(blindUnset.ResolvedContainer);
    }

    [Fact]
    public void IntentCascade_ExplicitDisabledSubtitlesNeverRevertsToDefault()
    {
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Users\Demo\Downloads\FluentYTDL");
        IntentLayer batchLayer = IntentLayer.Empty with
        {
            Subtitles = new SubtitleSelectionDisabled(),
            EmbedChapters = new BoolSettingDisabled(),
            RateLimitKiBps = new IntSettingExplicit(2048),
        };

        EffectiveIntent collapsed = IntentCascade.Collapse(global, batch: batchLayer);
        Assert.IsType<SubtitleSelectionDisabled>(collapsed.Subtitles);
        Assert.False(collapsed.EmbedChapters);
        Assert.Equal(2048, collapsed.RateLimitKiBps);
    }

    [Fact]
    public void PlanResolver_ExactManualVsAsrTrack_RespectsSelectionAndNeverEmitsKeepSubs()
    {
        CanonicalMedia media = LoadMedia("yt_ultrawide_hdr_multiaudio.json");
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        EffectiveIntent intent = IntentCascade.Collapse(
            global,
            item: IntentLayer.Empty with
            {
                Subtitles = new SubtitleSelectionExplicit(
                    ["asr:en-GB"],
                    SubtitleOutputFormat.Srt,
                    Embed: true,
                    KeepExternal: true),
            });

        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: false, AccountSabrRestricted: false, HasAccountCredential: true));

        Assert.True(plan.IsExecutable);
        Assert.Equal(SubtitleResolutionMode.ExactTracks, plan.Subtitles.ResolutionMode);
        Assert.Equal(["asr:en-GB"], plan.Subtitles.SelectedTrackIds);
        Assert.False(plan.CliSpec.WriteSub);
        Assert.True(plan.CliSpec.WriteAutoSub);
        Assert.True(plan.CliSpec.EmbedSubs);
        // No cleanup step when KeepExternal is true
        Assert.DoesNotContain(plan.PostProcessSteps, s => s.StepKey == "cleanup_external_subtitles_after_verified_embed");
    }

    [Fact]
    public void PlanResolver_ExplicitMissingFormat_BlocksWithoutSilentFallback()
    {
        CanonicalMedia media = LoadMedia("yt_shorts_portrait_1080.json");
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        EffectiveIntent intent = IntentCascade.Collapse(
            global,
            item: IntentLayer.Empty with
            {
                Video = new VideoSelectionExplicit("nonexistent-999"),
            });

        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: false, AccountSabrRestricted: false, HasAccountCredential: true));
        Assert.False(plan.IsExecutable);
        Assert.Equal("explicit_stream_missing", plan.BlockedReasonCode);
    }

    [Fact]
    public void PlanResolver_ClipPrecise_DisablesSubtitlesAndClaimsGlobalSlot()
    {
        CanonicalMedia media = LoadMedia("yt_ultrawide_hdr_multiaudio.json");
        GlobalDefaultsConfig global = WithSubtitlesOn(GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL"));
        EffectiveIntent intent = IntentCascade.Collapse(
            global,
            item: IntentLayer.Empty with
            {
                ClipSection = new ClipSectionExplicit(12.5, 65.0, ClipPrecisionMode.Precise),
            });

        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: false, AccountSabrRestricted: false, HasAccountCredential: true));
        Assert.True(plan.IsExecutable);
        Assert.True(plan.Clip.Enabled);
        Assert.True(plan.Clip.RequiresGlobalPreciseSlot);
        Assert.True(plan.CliSpec.ForceKeyframesAtCuts);
        Assert.False(plan.Subtitles.Enabled);
        Assert.Contains(plan.Diagnostics, d => d.Code == "clip_disables_subtitles");
    }

    [Fact]
    public void PlanResolver_BlindPresetAndQualityFloorCheck_BehaveConsistently()
    {
        GlobalDefaultsConfig global = WithSubtitlesOn(GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL"));
        EffectiveIntent intent = IntentCascade.Collapse(
            global,
            preset: IntentLayer.Empty with
            {
                Video = new VideoSelectionAuto(MaxNominalTier: 1080),
                MinAcceptableNominalTier = new IntSettingExplicit(1080),
            });

        RuntimeCapabilities restrictedEnv = new(PotEnabled: false, IsAnonymousMode: true, AccountSabrRestricted: false, HasAccountCredential: false);

        // Step 1: Deferred blind plan builds -S res:1080 + language filters
        ExecutionPlan blindPlan = PlanResolver.ResolvePlan(null, intent, restrictedEnv);
        Assert.True(blindPlan.IsExecutable);
        Assert.Equal(PlanFactsState.DeferredBlindPreset, blindPlan.FactsState);
        Assert.Contains("res:1080", blindPlan.CliSpec.FormatSortArgs);
        Assert.Contains("[language_preference>=?10]", blindPlan.CliSpec.FormatExpression);
        Assert.Equal(SubtitleResolutionMode.PatternFallback, blindPlan.Subtitles.ResolutionMode);

        // Step 2: Same intent against 720p SABR video blocks on floor BEFORE writing disk
        CanonicalMedia restricted720 = LoadMedia("yt_sabr_restricted_720p.json", sabrStderr: true);
        ExecutionPlan blockedPlan = PlanResolver.ResolvePlan(restricted720, intent, restrictedEnv);
        Assert.False(blockedPlan.IsExecutable);
        Assert.Equal("quality_below_floor", blockedPlan.BlockedReasonCode);
        Assert.True(blockedPlan.QualityCheck.ShowRestricted720pBanner);
        Assert.Contains(blockedPlan.Diagnostics, d => d.Code == "restricted_720p_hint" && d.SuggestedActionCode == "login_youtube");
    }

    [Fact]
    public void PlanResolver_LiveBroadcast_IsBlocked_And_AudioOnlyOwnsLoudnormAndAtl()
    {
        CanonicalMedia live = LoadMedia("yt_live_stream.json");
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        EffectiveIntent defaultIntent = IntentCascade.Collapse(global);

        ExecutionPlan blockedLive = PlanResolver.ResolvePlan(live, defaultIntent, new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: false, AccountSabrRestricted: false, HasAccountCredential: true));
        Assert.False(blockedLive.IsExecutable);
        Assert.Equal("live_stream_not_supported", blockedLive.BlockedReasonCode);

        CanonicalMedia ultrawide = LoadMedia("yt_ultrawide_hdr_multiaudio.json");
        EffectiveIntent audioIntent = IntentCascade.Collapse(
            global,
            item: IntentLayer.Empty with
            {
                DeliveryMode = new DeliveryModeExplicit(DeliveryMode.AudioOnly),
                AudioExtract = new AudioExtractExplicit(AudioExtractPreset.Mp3320),
                LoudnessNormalize = new BoolSettingExplicit(true),
            });

        ExecutionPlan audioPlan = PlanResolver.ResolvePlan(ultrawide, audioIntent, new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: false, AccountSabrRestricted: false, HasAccountCredential: true));
        Assert.True(audioPlan.IsExecutable);
        Assert.True(audioPlan.CliSpec.ExtractAudio);
        Assert.Equal("mp3", audioPlan.Container.ResolvedExtension);
        Assert.Contains(audioPlan.PostProcessSteps, s => s.Owner == ActionOwner.AppFfmpegLoudnorm);
        Assert.Contains(audioPlan.PostProcessSteps, s => s.Owner == ActionOwner.AppAtlNet);
    }

    [Fact]
    public void PlanResolver_DeprioritizesMaybeDrmAndDegradedStreams_AndPrefersNonSabrWhenClipping()
    {
        CanonicalMedia baseMedia = LoadMedia("yt_ultrawide_hdr_multiaudio.json");
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        EffectiveIntent defaultIntent = IntentCascade.Collapse(global);
        var healthyEnv = new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: true, AccountSabrRestricted: false, HasAccountCredential: false, PotReady: true);

        // 1. Clean 720p beats 1080p maybe-DRM and 1080p MISSING POT.
        VideoStreamFact maybe1080 = new("m1080", "mp4", 1920, 1080, 1080, 1080, 1080, 30, DynamicRangeKind.Sdr, "SDR", VideoCodecFamily.Avc1, "avc1", 4000, 4000, false, null, FileSizeKind.Unknown, "m3u8_native", null, HasMaybeDrm: true);
        VideoStreamFact pot1080 = new("p1080", "mp4", 1920, 1080, 1080, 1080, 1080, 30, DynamicRangeKind.Sdr, "SDR", VideoCodecFamily.Avc1, "avc1", 4000, 4000, false, null, FileSizeKind.Unknown, "https", "1080p MISSING POT", IsMissingPot: true);
        VideoStreamFact clean720 = new("c720", "mp4", 1280, 720, 720, 720, 720, 30, DynamicRangeKind.Sdr, "SDR", VideoCodecFamily.Avc1, "avc1", 2000, 2000, false, null, FileSizeKind.Unknown, "https", null);

        CanonicalMedia rankedMedia = baseMedia with { VideoStreams = [maybe1080, pot1080, clean720], MaxNominalVideoTier = 720, HasMissingPotStreams = true };
        ExecutionPlan rankedPlan = PlanResolver.ResolvePlan(rankedMedia, defaultIntent, healthyEnv);
        Assert.Equal("c720", rankedPlan.Video.SelectedFormatId);
        Assert.DoesNotContain(rankedPlan.Diagnostics, d => d.Code == "degraded_stream_fallback_used");

        // 2. When only maybe-DRM exists, it stays usable rather than disappearing.
        ExecutionPlan maybeOnlyPlan = PlanResolver.ResolvePlan(baseMedia with { VideoStreams = [maybe1080], MaxNominalVideoTier = 1080 }, defaultIntent, healthyEnv);
        Assert.True(maybeOnlyPlan.IsExecutable);
        Assert.Equal("m1080", maybeOnlyPlan.Video.SelectedFormatId);

        // 3. When only degraded streams remain, pick the least-broken one and emit degraded warning.
        VideoStreamFact damaged720 = clean720 with { FormatId = "d720", IsDamagedOrBroken = true, FormatNote = "DAMAGED" };
        ExecutionPlan degradedPlan = PlanResolver.ResolvePlan(baseMedia with { VideoStreams = [pot1080, damaged720], MaxNominalVideoTier = 1080, HasMissingPotStreams = true }, defaultIntent, healthyEnv);
        Assert.Equal("p1080", degradedPlan.Video.SelectedFormatId);
        Assert.Contains(degradedPlan.Diagnostics, d => d.Code == "degraded_stream_fallback_used" && d.Severity == PlanDiagnosticSeverity.Warning);

        // 4. When clipping, equal-tier non-SABR stream wins over SABR stream.
        VideoStreamFact sabr1080 = clean720 with { FormatId = "s1080", Width = 1920, Height = 1080, ShortEdge = 1080, EffectiveShortEdge = 1080, NominalTier = 1080, Protocol = "sabr", VideoBitrateKbps = 5000 };
        VideoStreamFact https1080 = sabr1080 with { FormatId = "h1080", Protocol = "https", VideoBitrateKbps = 4500 };
        EffectiveIntent clipIntent = defaultIntent with { ClipSection = new ClipSectionExplicit(5, 15, ClipPrecisionMode.Coarse) };
        ExecutionPlan clipPlan = PlanResolver.ResolvePlan(baseMedia with { VideoStreams = [sabr1080, https1080], MaxNominalVideoTier = 1080 }, clipIntent, healthyEnv);
        Assert.Equal("h1080", clipPlan.Video.SelectedFormatId);
    }

    [Fact]
    public void PlanResolver_Restricted720pBanner_UsesPotReadinessAndDistinguishesHealthyGuestVsTempGuest()
    {
        CanonicalMedia native720 = LoadMedia("yt_sabr_restricted_720p.json", sabrStderr: false);
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        EffectiveIntent intent = IntentCascade.Collapse(global);

        // 1. POT enabled but server NOT ready -> shows restricted banner even with zero JSON/stderr markers.
        var brokenPotEnv = new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: true, AccountSabrRestricted: false, HasAccountCredential: false, PotReady: false);
        ExecutionPlan brokenPotPlan = PlanResolver.ResolvePlan(native720, intent, brokenPotEnv);
        Assert.True(brokenPotPlan.QualityCheck.ShowRestricted720pBanner);
        Assert.Contains(brokenPotPlan.Diagnostics, d => d.Code == "restricted_720p_hint" && d.SuggestedActionCode == "enable_pot");

        // 2. Guest with ready POT and native 720p (no SABR/MISSING POT markers) -> no false-positive warning.
        var healthyGuestEnv = new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: true, AccountSabrRestricted: false, HasAccountCredential: false, PotReady: true);
        ExecutionPlan healthyGuestPlan = PlanResolver.ResolvePlan(native720, intent, healthyGuestEnv);
        Assert.False(healthyGuestPlan.QualityCheck.ShowRestricted720pBanner);
        Assert.DoesNotContain(healthyGuestPlan.Diagnostics, d => d.Code == "restricted_720p_hint");

        // 3. Temporary guest with saved account when SABR/MISSING POT restriction appears -> suggests exit_guest_mode.
        CanonicalMedia restrictedGuest720 = native720 with { SabrRestrictedSuspected = true };
        var tempGuestWithAccountEnv = new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: true, AccountSabrRestricted: false, HasAccountCredential: true, PotReady: true);
        ExecutionPlan tempGuestPlan = PlanResolver.ResolvePlan(restrictedGuest720, intent, tempGuestWithAccountEnv);
        Assert.True(tempGuestPlan.QualityCheck.ShowRestricted720pBanner);
        Assert.Contains(tempGuestPlan.Diagnostics, d => d.Code == "restricted_720p_hint" && d.SuggestedActionCode == "exit_guest_mode");
    }

    [Fact]
    public void PlanResolver_ExplicitMuxedVideoStream_SuppressesSeparateAudioAndMergeMux()
    {
        CanonicalMedia baseMedia = LoadMedia("yt_sabr_restricted_720p.json");
        VideoStreamFact? template = baseMedia.VideoStreams.FirstOrDefault();
        Assert.NotNull(template);

        VideoStreamFact muxedStream = template! with
        {
            FormatId = "22",
            Ext = "mp4",
            CodecFamily = VideoCodecFamily.Avc1,
            RawVideoCodec = "avc1.64001F",
            HasBundledAudio = true,
            IsMissingPot = false,
            IsDamagedOrBroken = false,
        };
        AudioStreamFact separateAudio1 = new(
            FormatId: "140",
            Ext: "m4a",
            CodecFamily: AudioCodecFamily.Aac,
            RawAudioCodec: "mp4a.40.2",
            LanguageCode: "en",
            DisplayLanguage: "English",
            Role: AudioTrackRole.Original,
            LanguagePreference: 10,
            AudioBitrateKbps: 128,
            SampleRateHz: 44100,
            Channels: 2,
            SizeBytes: 2_000_000,
            SizeKind: FileSizeKind.Exact,
            FormatNote: "medium");
        AudioStreamFact separateAudio2 = separateAudio1 with { FormatId = "251", Ext = "webm", CodecFamily = AudioCodecFamily.Opus, RawAudioCodec = "opus", LanguageCode = "ja" };

        CanonicalMedia muxedMedia = baseMedia with
        {
            VideoStreams = [muxedStream],
            AudioStreams = [separateAudio1, separateAudio2],
        };

        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        IntentLayer layer = IntentLayer.Empty with
        {
            Video = new VideoSelectionExplicit("22"),
            Audio = new AudioSelectionExplicit(["140", "251"], EnableMultistreams: true),
            PreferredContainer = new ContainerExplicit(ContainerKind.Mp4),
        };
        EffectiveIntent intent = IntentCascade.Collapse(global, layer);

        ExecutionPlan plan = PlanResolver.ResolvePlan(
            muxedMedia,
            intent,
            new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: false, AccountSabrRestricted: false, HasAccountCredential: true, PotReady: true));

        Assert.True(plan.IsExecutable);
        Assert.False(plan.Audio.Enabled);
        Assert.Empty(plan.Audio.SelectedFormatIds);
        Assert.False(plan.Audio.UseMultistreams);
        Assert.Equal("22", plan.CliSpec.FormatExpression);
        Assert.DoesNotContain("+", plan.CliSpec.FormatExpression, StringComparison.Ordinal);
        Assert.DoesNotContain(plan.PostProcessSteps, s => s.StepKey == "merge_mux");
        Assert.Equal("mp4", plan.Container.ResolvedExtension);
    }
}
