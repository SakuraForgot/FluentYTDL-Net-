using System.Text.Json;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Routing;

namespace FluentYTDL.Core.Tests;

/// <summary>
/// Regression cases from the 2026-11-19 review of the Route B contracts and planner.
/// </summary>
public sealed class ReviewRegressionTests
{
    private static readonly RuntimeCapabilities LoggedIn = new(
        PotEnabled: true,
        IsAnonymousMode: false,
        AccountSabrRestricted: false,
        HasAccountCredential: true);

    private static CanonicalMedia LoadMedia(string fixtureName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureName);
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        return CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "yt:test", sabrDetectedInStderr: false);
    }

    private static EffectiveIntent DefaultIntent() =>
        IntentCascade.Collapse(GlobalDefaultsConfig.CreateDefault(@"C:\dl"));

    // ---------- Defaults (user-confirmed 2026-11-19) ----------

    [Fact]
    public void Defaults_SubtitlesOff_CoverEmbedded_ContainerAuto()
    {
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\dl");
        EffectiveIntent intent = IntentCascade.Collapse(global);

        Assert.IsType<SubtitleSelectionDisabled>(intent.Subtitles);
        Assert.Equal(["zh-Hans", "en"], global.SubtitleDefaults.PreferredLangs);
        CoverSelectionAuto cover = Assert.IsType<CoverSelectionAuto>(intent.Cover);
        Assert.True(cover.Embed);
        Assert.Equal(ContainerKind.Auto, intent.PreferredContainer);
    }

    [Theory]
    [InlineData("yt_shorts_portrait_1080.json", "mp4")]           // h264 mp4 + m4a -> lossless mp4
    [InlineData("yt_ultrawide_hdr_multiaudio.json", "webm")]      // vp9 webm + opus webm -> lossless webm
    public void DefaultAutoContainer_PicksLosslessMergeContainer(string fixture, string expected)
    {
        ExecutionPlan plan = PlanResolver.ResolvePlan(LoadMedia(fixture), DefaultIntent(), LoggedIn);

        Assert.Equal(expected, plan.Container.ResolvedContainer);
        Assert.False(plan.Container.Overridden);
        Assert.DoesNotContain(plan.Diagnostics, d => d.Code.StartsWith("codec_", StringComparison.Ordinal));
        Assert.False(plan.Subtitles.Enabled);
    }

    [Fact]
    public void DefaultBlindPlan_LeavesMergeContainerToYtDlp_WithoutSubtitleUpgrade()
    {
        ExecutionPlan blind = PlanResolver.ResolvePlan(null, DefaultIntent(), LoggedIn);

        Assert.Null(blind.CliSpec.MergeOutputFormat);
        Assert.False(blind.CliSpec.WriteSub);
        Assert.False(blind.CliSpec.WriteAutoSub);
        Assert.DoesNotContain(blind.Diagnostics, d => d.Code.StartsWith("container_upgraded", StringComparison.Ordinal));
    }

    // ---------- URL routing ----------

    [Fact]
    public void YoutuBeShortLink_NormalizesToWatchUrlAndKeepsTimestamp()
    {
        ParsedUrlTarget t = UrlTargetParser.ParseSingle("https://youtu.be/dQw4w9WgXcQ?si=abc&t=1m30s");

        Assert.True(t.Accepted);
        Assert.Equal("dQw4w9WgXcQ", t.VideoId);
        Assert.Equal(90, t.StartTimestampSeconds);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=1m30s", t.NormalizedUrl);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://youtu.be/abc")]
    [InlineData("https://www.youtube.com/shorts/abc$defghij")]
    public void MalformedVideoId_IsRejected(string url)
    {
        ParsedUrlTarget t = UrlTargetParser.ParseSingle(url);

        Assert.False(t.Accepted);
        Assert.Equal(UrlTargetKind.Invalid, t.TargetKind);
        Assert.Equal("yt_invalid_video_id", t.RejectionCode);
    }

    [Theory]
    [InlineData("https://www.youtube.com/@MrBeast/community")]
    [InlineData("https://www.youtube.com/@MrBeast/about")]
    [InlineData("https://www.youtube.com/channel/UCX6OQ3DkcsbYNE6H8uQQuVA/store")]
    [InlineData("https://www.youtube.com/linustechtips/community")]
    public void ChannelTabsWithoutMedia_AreRejected(string url)
    {
        ParsedUrlTarget t = UrlTargetParser.ParseSingle(url);

        Assert.False(t.Accepted);
        Assert.Equal("yt_channel_tab_no_media", t.RejectionCode);
    }

    [Fact]
    public void FeaturedChannelHome_MapsToVideosTabUrl()
    {
        ParsedUrlTarget t = UrlTargetParser.ParseSingle("https://www.youtube.com/@MrBeast/featured");

        Assert.True(t.Accepted);
        Assert.Equal(ChannelTabKind.Videos, t.ChannelTab);
        Assert.Equal("https://www.youtube.com/@MrBeast/videos", t.NormalizedUrl);
    }

    [Fact]
    public void StreamsTab_IsNotTreatedAsLivePath()
    {
        ParsedUrlTarget t = UrlTargetParser.ParseSingle("https://www.youtube.com/@MrBeast/streams");

        Assert.True(t.Accepted);
        Assert.Equal(ChannelTabKind.Streams, t.ChannelTab);
        Assert.False(t.IsLivePath);
    }

    [Fact]
    public void AttributionLink_UnwrapsInnerVideo()
    {
        ParsedUrlTarget t = UrlTargetParser.ParseSingle(
            "https://www.youtube.com/attribution_link?u=%2Fwatch%3Fv%3DdQw4w9WgXcQ");

        Assert.True(t.Accepted);
        Assert.Equal(UrlTargetKind.YtVideo, t.TargetKind);
        Assert.Equal("dQw4w9WgXcQ", t.VideoId);
    }

    [Fact]
    public void Batch_SplitsSpaceSeparatedLinks_DeduplicatesAndKeepsSearchQueries()
    {
        BatchParseResult b = UrlTargetParser.ParseBatch(
            "https://youtu.be/dQw4w9WgXcQ\n"
            + "https://www.youtube.com/watch?v=dQw4w9WgXcQ https://youtu.be/aaaaaaaaaaa\n"
            + "ytsearch5:lofi hip hop");

        Assert.Equal(3, b.Targets.Count);
        Assert.Equal("dQw4w9WgXcQ", b.Targets[0].VideoId);
        Assert.Equal("aaaaaaaaaaa", b.Targets[1].VideoId);
        Assert.Equal(UrlTargetKind.YtSearch, b.Targets[2].TargetKind);
        Assert.Equal("lofi hip hop", b.Targets[2].SearchQuery);
    }

    // ---------- Blind (fact-less) plans ----------

    [Fact]
    public void BlindPlan_RequiresFactsBeforeExecution_ResolvedPlanDoesNot()
    {
        ExecutionPlan blind = PlanResolver.ResolvePlan(null, DefaultIntent(), LoggedIn);
        ExecutionPlan resolved = PlanResolver.ResolvePlan(LoadMedia("yt_shorts_portrait_1080.json"), DefaultIntent(), LoggedIn);

        Assert.True(blind.RequiresFactsBeforeExecution);
        Assert.True(blind.Receipt.RequiresFactsBeforeExecution);
        Assert.False(resolved.RequiresFactsBeforeExecution);
        Assert.False(resolved.Receipt.RequiresFactsBeforeExecution);
    }

    [Fact]
    public void BlindPlan_ManualAndAsr_DoesNotRequestAutomaticCaptions()
    {
        EffectiveIntent intent = DefaultIntent() with
        {
            Subtitles = new SubtitleSelectionAuto(["zh-Hans", "en"], SubtitleSourcePolicy.ManualAndAsr),
        };

        ExecutionPlan blind = PlanResolver.ResolvePlan(null, intent, LoggedIn);

        Assert.True(blind.CliSpec.WriteSub);
        Assert.False(blind.CliSpec.WriteAutoSub);
        Assert.Contains(blind.Diagnostics, d => d.Code == "subtitle_asr_deferred_until_facts");
    }

    [Fact]
    public void BlindPlan_PolicyAll_StillRequestsAutomaticCaptions()
    {
        EffectiveIntent intent = DefaultIntent() with
        {
            Subtitles = new SubtitleSelectionAuto(["zh-Hans"], SubtitleSourcePolicy.All),
        };

        ExecutionPlan blind = PlanResolver.ResolvePlan(null, intent, LoggedIn);

        Assert.True(blind.CliSpec.WriteAutoSub);
    }

    [Fact]
    public void BlindPlan_QualityFloor_IsReportedAsDeferred()
    {
        EffectiveIntent intent = DefaultIntent() with { MinAcceptableNominalTier = 1080 };

        ExecutionPlan blind = PlanResolver.ResolvePlan(null, intent, LoggedIn);

        Assert.True(blind.RequiresFactsBeforeExecution);
        Assert.Contains(blind.Diagnostics, d => d.Code == "quality_floor_deferred_until_facts");
    }

    // ---------- Multi-audio ----------

    [Fact]
    public void AutoMultistream_SelectsOneTrackPerPreferredLanguage()
    {
        EffectiveIntent intent = DefaultIntent() with
        {
            PreferredContainer = ContainerKind.Auto,
            Audio = new AudioSelectionAuto(
                AudioSelectionStrategy.OriginalFirst,
                ["zh-Hans", "en"],
                AllowDescriptive: false,
                EnableMultistreams: true),
        };

        ExecutionPlan plan = PlanResolver.ResolvePlan(LoadMedia("yt_ultrawide_hdr_multiaudio.json"), intent, LoggedIn);

        Assert.True(plan.Audio.UseMultistreams);
        Assert.Equal(3, plan.Audio.SelectedFormatIds.Count);
        Assert.Contains("251-dub-zh", plan.Audio.SelectedFormatIds);
        Assert.Contains("140-def-en", plan.Audio.SelectedFormatIds);
        Assert.DoesNotContain("233", plan.Audio.SelectedFormatIds);
        Assert.Equal(3, plan.CliSpec.FormatExpression!.Split('+').Length - 1);
        Assert.Equal("mkv", plan.Container.ResolvedContainer);
    }

    [Fact]
    public void AutoMultistream_WithSingleAvailableLanguage_StaysSingleTrack()
    {
        EffectiveIntent intent = DefaultIntent() with
        {
            Audio = new AudioSelectionAuto(
                AudioSelectionStrategy.OriginalFirst,
                ["zh-Hans", "en"],
                AllowDescriptive: false,
                EnableMultistreams: true),
        };

        ExecutionPlan plan = PlanResolver.ResolvePlan(LoadMedia("yt_shorts_portrait_1080.json"), intent, LoggedIn);

        Assert.False(plan.Audio.UseMultistreams);
        Assert.Single(plan.Audio.SelectedFormatIds);
        Assert.Equal("mp4", plan.Container.ResolvedContainer);
    }

    [Fact]
    public void BlindMultistream_RequestsOneAudioPerLanguageBeforeFallback()
    {
        EffectiveIntent intent = DefaultIntent() with
        {
            Audio = new AudioSelectionAuto(
                AudioSelectionStrategy.LanguageFirst,
                ["ja", "en"],
                AllowDescriptive: false,
                EnableMultistreams: true),
        };

        ExecutionPlan blind = PlanResolver.ResolvePlan(null, intent, LoggedIn);

        Assert.StartsWith("bv*+ba[language^=ja]+ba[language^=en]/", blind.CliSpec.FormatExpression);
        Assert.EndsWith("/bv*+ba/b", blind.CliSpec.FormatExpression);
        Assert.True(blind.CliSpec.AudioMultistreams);
    }

    // ---------- Subtitle formats ----------

    [Fact]
    public void EmbeddedAss_UpgradesMp4ToMkv()
    {
        EffectiveIntent intent = DefaultIntent() with
        {
            Subtitles = new SubtitleSelectionAuto(["en"], SubtitleSourcePolicy.ManualAndAsr, OutputFormat: SubtitleOutputFormat.Ass),
        };

        ExecutionPlan plan = PlanResolver.ResolvePlan(LoadMedia("yt_ultrawide_hdr_multiaudio.json"), intent, LoggedIn);

        Assert.Equal("mkv", plan.Container.ResolvedContainer);
        Assert.Equal("subtitle_ass_styling", plan.Container.ReasonCode);
    }

    [Fact]
    public void Lrc_IsDeliveredExternallyOnly()
    {
        EffectiveIntent intent = DefaultIntent() with
        {
            Subtitles = new SubtitleSelectionAuto(["en"], SubtitleSourcePolicy.ManualAndAsr, OutputFormat: SubtitleOutputFormat.Lrc, Embed: true, KeepExternal: false),
        };

        ExecutionPlan plan = PlanResolver.ResolvePlan(LoadMedia("yt_ultrawide_hdr_multiaudio.json"), intent, LoggedIn);

        Assert.False(plan.Subtitles.Embed);
        Assert.True(plan.Subtitles.KeepExternal);
        Assert.False(plan.CliSpec.EmbedSubs);
        Assert.Contains(plan.Diagnostics, d => d.Code == "subtitle_lrc_external_only");
    }

    // ---------- Smaller fixes ----------

    [Fact]
    public void BestOriginalAudio_ResolvesRealExtensionFromCodec()
    {
        EffectiveIntent intent = DefaultIntent() with
        {
            DeliveryMode = DeliveryMode.AudioOnly,
            AudioExtractPreset = AudioExtractPreset.BestOriginal,
        };

        ExecutionPlan plan = PlanResolver.ResolvePlan(LoadMedia("yt_ultrawide_hdr_multiaudio.json"), intent, LoggedIn);

        Assert.Equal("251-orig-ja", plan.CliSpec.FormatExpression);
        Assert.Equal("opus", plan.Container.ResolvedExtension);
        Assert.Equal("best", plan.CliSpec.AudioFormat);
    }

    [Fact]
    public void ClipStartingAfterEnd_IsBlocked()
    {
        EffectiveIntent intent = DefaultIntent() with { ClipSection = new ClipSectionExplicit(40, 60) };

        ExecutionPlan plan = PlanResolver.ResolvePlan(LoadMedia("yt_shorts_portrait_1080.json"), intent, LoggedIn);

        Assert.False(plan.IsExecutable);
        Assert.Equal("clip_range_exceeds_duration", plan.BlockedReasonCode);
    }

    [Fact]
    public void ClipEndBeyondDuration_IsClampedToDuration()
    {
        EffectiveIntent intent = DefaultIntent() with { ClipSection = new ClipSectionExplicit(10, 99999) };

        ExecutionPlan plan = PlanResolver.ResolvePlan(LoadMedia("yt_shorts_portrait_1080.json"), intent, LoggedIn);

        Assert.True(plan.IsExecutable);
        Assert.Equal(38.0, plan.Clip.EndSeconds);
        Assert.Equal("*00:00:10-00:00:38", plan.CliSpec.DownloadSections);
        Assert.Contains(plan.Diagnostics, d => d.Code == "clip_end_clamped_to_duration");
    }

    [Fact]
    public void ExplicitCoverCandidate_IsFetchedByAppNotByYtDlp()
    {
        EffectiveIntent intent = DefaultIntent() with { Cover = new CoverSelectionExplicit("mqdefault") };

        ExecutionPlan plan = PlanResolver.ResolvePlan(LoadMedia("yt_ultrawide_hdr_multiaudio.json"), intent, LoggedIn);

        Assert.True(plan.Cover.FetchSelectedCandidateDirectly);
        Assert.False(plan.CliSpec.WriteThumbnail);
        Assert.Contains(plan.PostProcessSteps, s => s.StepKey == "fetch_selected_cover_candidate" && s.Owner == ActionOwner.AppDirectHttp);
    }

    [Fact]
    public void DisabledOrBlankOutputSettings_FallBackToInheritedValues()
    {
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\dl");
        IntentLayer item = IntentLayer.Empty with
        {
            OutputDirectory = new StringSettingDisabled(),
            FilenameTemplate = new StringSettingExplicit("  "),
        };

        EffectiveIntent intent = IntentCascade.Collapse(global, item: item);

        Assert.Equal(@"C:\dl", intent.OutputDirectory);
        Assert.Equal(global.FilenameTemplate, intent.FilenameTemplate);
    }

    // ---------- Round 8 follow-up hardening ----------

    [Fact]
    public void BareChannelUrl_NormalizesToVideosTabUrl()
    {
        ParsedUrlTarget handleOnly = UrlTargetParser.ParseSingle("https://www.youtube.com/@MrBeast");
        Assert.True(handleOnly.Accepted);
        Assert.Equal(UrlTargetKind.YtChannel, handleOnly.TargetKind);
        Assert.Equal(ChannelTabKind.Videos, handleOnly.ChannelTab);
        Assert.Equal("https://www.youtube.com/@MrBeast/videos", handleOnly.NormalizedUrl);

        ParsedUrlTarget channelIdOnly = UrlTargetParser.ParseSingle("https://www.youtube.com/channel/UCX6OQ3DkcsbYNE6H8uQQuVA");
        Assert.True(channelIdOnly.Accepted);
        Assert.Equal("https://www.youtube.com/channel/UCX6OQ3DkcsbYNE6H8uQQuVA/videos", channelIdOnly.NormalizedUrl);

        // Single-segment custom paths still need remote probing before assuming a channel tab.
        ParsedUrlTarget customPath = UrlTargetParser.ParseSingle("https://www.youtube.com/LinusTechTips");
        Assert.True(customPath.NeedsRemoteProbe);
        Assert.Equal(UrlTargetKind.YtCustomPath, customPath.TargetKind);
        Assert.Equal("https://www.youtube.com/LinusTechTips", customPath.NormalizedUrl);
    }

    [Fact]
    public void AutoMultistream_DoesNotGrabMacroVariantWhenPreferenceAlreadySatisfied()
    {
        CanonicalMedia baseMedia = LoadMedia("yt_ultrawide_hdr_multiaudio.json");
        AudioStreamFact zhHans = new("251-zh-hans", "webm", AudioCodecFamily.Opus, "opus", "zh-Hans", "Chinese (Simplified)", AudioTrackRole.Dub, -1, 160, 48000, 2, null, FileSizeKind.Unknown, null);
        AudioStreamFact zhHant = new("251-zh-hant", "webm", AudioCodecFamily.Opus, "opus", "zh-Hant", "Chinese (Traditional)", AudioTrackRole.Dub, -1, 160, 48000, 2, null, FileSizeKind.Unknown, null);
        AudioStreamFact enUs = baseMedia.AudioStreams.Single(a => a.FormatId == "140-def-en");
        CanonicalMedia media = baseMedia with { AudioStreams = [zhHans, zhHant, enUs] };

        EffectiveIntent intent = DefaultIntent() with
        {
            Audio = new AudioSelectionAuto(
                AudioSelectionStrategy.LanguageFirst,
                ["zh-Hans", "en"],
                AllowDescriptive: false,
                EnableMultistreams: true),
        };

        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, LoggedIn);

        Assert.Equal(["251-zh-hans", "140-def-en"], plan.Audio.SelectedFormatIds);
        Assert.DoesNotContain("251-zh-hant", plan.Audio.SelectedFormatIds);
    }

    [Fact]
    public void BlindMultistream_CanonicalizesLowercaseLanguageTags()
    {
        EffectiveIntent intent = DefaultIntent() with
        {
            Audio = new AudioSelectionAuto(
                AudioSelectionStrategy.LanguageFirst,
                ["zh-hans", "en-gb"],
                AllowDescriptive: false,
                EnableMultistreams: true),
        };

        ExecutionPlan blind = PlanResolver.ResolvePlan(null, intent, LoggedIn);

        Assert.StartsWith("bv*+ba[language^=zh-Hans]+ba[language^=en-GB]/", blind.CliSpec.FormatExpression);
    }

    [Fact]
    public void ExplicitCoverMissingOrBlind_BlocksWithoutSilentFallback()
    {
        EffectiveIntent intent = DefaultIntent() with { Cover = new CoverSelectionExplicit("nonexistent_thumb") };

        ExecutionPlan resolvedBlocked = PlanResolver.ResolvePlan(LoadMedia("yt_ultrawide_hdr_multiaudio.json"), intent, LoggedIn);
        Assert.False(resolvedBlocked.IsExecutable);
        Assert.Equal("explicit_cover_missing", resolvedBlocked.BlockedReasonCode);

        ExecutionPlan blindBlocked = PlanResolver.ResolvePlan(null, intent, LoggedIn);
        Assert.False(blindBlocked.IsExecutable);
        Assert.Equal("explicit_stream_requires_media", blindBlocked.BlockedReasonCode);

        EffectiveIntent coverOnlyMissing = intent with { DeliveryMode = DeliveryMode.CoverOnly };
        ExecutionPlan coverOnlyBlocked = PlanResolver.ResolvePlan(LoadMedia("yt_ultrawide_hdr_multiaudio.json"), coverOnlyMissing, LoggedIn);
        Assert.False(coverOnlyBlocked.IsExecutable);
        Assert.Equal("explicit_cover_missing", coverOnlyBlocked.BlockedReasonCode);
    }
}
