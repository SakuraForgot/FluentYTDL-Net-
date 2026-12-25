using System.Globalization;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Sabr;

namespace FluentYTDL.Core.Planning;

public static class PlanResolver
{
    public static ExecutionPlan ResolvePlan(
        CanonicalMedia? media,
        EffectiveIntent intent,
        RuntimeCapabilities env,
        YouTubeSabrPolicy? sabrPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(env);

        List<PlanDiagnostic> diagnostics = [];
        PlanFactsState factsState = media is not null
            ? PlanFactsState.ResolvedFromCanonical
            : PlanFactsState.DeferredBlindPreset;

        if (media?.Summary.LiveState is LiveBroadcastState.IsLive or LiveBroadcastState.IsUpcoming)
        {
            diagnostics.Add(new PlanDiagnostic(
                Code: "live_stream_not_supported",
                Severity: PlanDiagnosticSeverity.Blocked,
                Parameters: new Dictionary<string, string>
                {
                    ["liveState"] = media.Summary.LiveState.ToString().ToLowerInvariant(),
                }));
            return CreateBlockedPlan(factsState, intent, "live_stream_not_supported", diagnostics);
        }

        ClipPlan clipPlan = BuildClipPlan(intent, media?.Summary.DurationSeconds, diagnostics, out string? clipBlockedReason);
        if (clipBlockedReason is not null)
        {
            return CreateBlockedPlan(factsState, intent, clipBlockedReason, diagnostics);
        }

        if (intent.DeliveryMode == DeliveryMode.CoverOnly)
        {
            return BuildCoverOnlyPlan(media, intent, factsState, diagnostics);
        }

        if (intent.DeliveryMode == DeliveryMode.SubtitleOnly)
        {
            return BuildSubtitleOnlyPlan(media, intent, env, factsState, diagnostics);
        }

        bool isAudioOnly = intent.DeliveryMode == DeliveryMode.AudioOnly;
        bool includeAudio = isAudioOnly || (intent.DeliveryMode == DeliveryMode.VideoWithAudio && intent.Audio is not AudioSelectionDisabled);
        bool includeVideo = !isAudioOnly && intent.Video is not VideoSelectionDisabled;

        // 1. Video resolution
        VideoStreamFact? selectedVideo = null;
        int? targetNominalTier = intent.Video is VideoSelectionAuto va ? va.MaxNominalTier : null;
        if (includeVideo)
        {
            if (media is null)
            {
                if (intent.Video is VideoSelectionExplicit)
                {
                    diagnostics.Add(new PlanDiagnostic(
                        Code: "explicit_stream_requires_media",
                        Severity: PlanDiagnosticSeverity.Blocked,
                        Parameters: new Dictionary<string, string> { ["dimension"] = "video" }));
                    return CreateBlockedPlan(factsState, intent, "explicit_stream_requires_media", diagnostics);
                }
            }
            else
            {
                if (!TrySelectVideoStream(media, intent.Video, clipPlan.Enabled, sabrPolicy, diagnostics, out selectedVideo, out string? vBlocked))
                {
                    return CreateBlockedPlan(factsState, intent, vBlocked!, diagnostics);
                }
            }
        }

        VideoPlan videoPlan = new(
            Enabled: includeVideo,
            SelectedFormatId: selectedVideo?.FormatId,
            TargetNominalTier: targetNominalTier ?? selectedVideo?.NominalTier,
            SelectedNominalTier: selectedVideo?.NominalTier,
            SelectedCodecLabel: selectedVideo?.RawVideoCodec ?? (selectedVideo?.CodecFamily is { } vcf && vcf != VideoCodecFamily.Unknown ? vcf.ToString().ToLowerInvariant() : null),
            DynamicRange: selectedVideo?.DynamicRange);

        // 2. Quality floor & <=720p restricted check
        QualityCheckResult qualityCheck = EvaluateQualityCheck(media, intent, env, videoPlan, includeVideo, sabrPolicy, diagnostics, out string? qBlocked);

        // 3. Audio resolution
        List<AudioStreamFact> selectedAudios = [];
        List<AudioRankingEntry> rankingPreview = [];
        AudioSelectionStrategy audioStrategy = intent.Audio is AudioSelectionAuto aa
            ? aa.Strategy
            : AudioSelectionStrategy.OriginalFirst;
        bool useMultistreams = intent.Audio switch
        {
            AudioSelectionAuto autoAudio => autoAudio.EnableMultistreams,
            AudioSelectionExplicit expAudio => expAudio.EnableMultistreams || expAudio.FormatIds.Count > 1,
            _ => false,
        };
        IReadOnlyList<string> preferredAudioLangs = intent.Audio is AudioSelectionAuto autoLangs
            ? autoLangs.PreferredLangs
            : [];
        bool allowDescriptive = intent.Audio is AudioSelectionAuto autoDesc && autoDesc.AllowDescriptive;
        bool needSeparateAudio = includeAudio && (isAudioOnly || selectedVideo?.HasBundledAudio != true);

        if (!needSeparateAudio)
        {
            useMultistreams = false;
        }
        else
        {
            if (media is null)
            {
                if (intent.Audio is AudioSelectionExplicit)
                {
                    diagnostics.Add(new PlanDiagnostic(
                        Code: "explicit_stream_requires_media",
                        Severity: PlanDiagnosticSeverity.Blocked,
                        Parameters: new Dictionary<string, string> { ["dimension"] = "audio" }));
                    return CreateBlockedPlan(factsState, intent, "explicit_stream_requires_media", diagnostics);
                }
            }
            else if (media.AudioStreams.Count > 0)
            {
                string? prefContainer = isAudioOnly ? null : ContainerResolver.ContainerKindToString(intent.PreferredContainer);
                if (!TrySelectAudioStreams(
                        media,
                        intent.Audio,
                        prefContainer,
                        diagnostics,
                        out selectedAudios,
                        out rankingPreview,
                        out string? aBlocked))
                {
                    return CreateBlockedPlan(factsState, intent, aBlocked!, diagnostics);
                }

                // With facts, multistreams follows what was actually selected: one track means a
                // plain merge (no needless MKV upgrade), several tracks force --audio-multistreams.
                useMultistreams = selectedAudios.Count > 1;

                if (selectedAudios.Any(a => a.Role == AudioTrackRole.Descriptive) && !allowDescriptive)
                {
                    diagnostics.Add(new PlanDiagnostic(
                        Code: "audio_descriptive_fallback_used",
                        Severity: PlanDiagnosticSeverity.Warning,
                        Parameters: new Dictionary<string, string>()));
                }
            }
        }

        AudioPlan audioPlan = new(
            Enabled: needSeparateAudio,
            SelectedFormatIds: selectedAudios.Select(a => a.FormatId).ToList(),
            Strategy: audioStrategy,
            UseMultistreams: useMultistreams,
            AudioRankingPreview: rankingPreview);

        bool autoDegradedVideo = selectedVideo is { } sv
            && intent.Video is not VideoSelectionExplicit
            && (sv.IsMissingPot || sv.IsDamagedOrBroken);
        bool autoDegradedAudio = intent.Audio is not AudioSelectionExplicit
            && selectedAudios.Any(a => a.IsMissingPot || a.IsDamagedOrBroken);
        if (autoDegradedVideo || autoDegradedAudio)
        {
            diagnostics.Add(new PlanDiagnostic(
                Code: "degraded_stream_fallback_used",
                Severity: PlanDiagnosticSeverity.Warning,
                Parameters: new Dictionary<string, string>()));
        }

        // 4. Subtitle resolution (disabled cleanly when audio-only or clip active)
        SubtitlePlan subtitlePlan;
        if (isAudioOnly || clipPlan.Enabled)
        {
            if (clipPlan.Enabled && intent.Subtitles is not SubtitleSelectionDisabled)
            {
                diagnostics.Add(new PlanDiagnostic(
                    Code: "clip_disables_subtitles",
                    Severity: PlanDiagnosticSeverity.Info,
                    Parameters: new Dictionary<string, string>()));
            }

            subtitlePlan = CreateDisabledSubtitlePlan(intent.Subtitles);
        }
        else
        {
            if (!TryResolveSubtitles(media, intent.Subtitles, env, allowEmbed: true, diagnostics, out subtitlePlan, out string? subBlocked))
            {
                return CreateBlockedPlan(factsState, intent, subBlocked!, diagnostics);
            }
        }

        // 4b. LRC is a lyrics format, not a video subtitle track: deliver it as an external file only.
        if (subtitlePlan.Enabled && subtitlePlan.Embed && subtitlePlan.OutputFormat == SubtitleOutputFormat.Lrc)
        {
            subtitlePlan = subtitlePlan with { Embed = false, KeepExternal = true };
            diagnostics.Add(new PlanDiagnostic(
                Code: "subtitle_lrc_external_only",
                Severity: PlanDiagnosticSeverity.Info,
                Parameters: new Dictionary<string, string>()));
        }

        // 5. Container resolution (depends on selected streams, multi-audio, embedded subtitles)
        bool embedSubtitlesEffective = subtitlePlan.Enabled
            && subtitlePlan.Embed
            && subtitlePlan.ResolutionMode is SubtitleResolutionMode.ExactTracks or SubtitleResolutionMode.PatternFallback;

        int subtitleLangCount = subtitlePlan.SubLangsArgs.Count;
        ContainerResolution container = ContainerResolver.Resolve(
            audioOnly: isAudioOnly,
            userContainer: intent.PreferredContainer,
            videoExt: selectedVideo?.Ext,
            audioExt: selectedAudios.FirstOrDefault()?.Ext,
            embedSubtitles: embedSubtitlesEffective,
            subtitleLangCount: subtitleLangCount,
            audioTrackCount: Math.Max(1, selectedAudios.Count),
            audioMultistreamsRequested: useMultistreams,
            audioExtractPreset: intent.AudioExtractPreset,
            embedStyledSubtitles: embedSubtitlesEffective && subtitlePlan.OutputFormat == SubtitleOutputFormat.Ass,
            audioCodec: selectedAudios.FirstOrDefault()?.CodecFamily);

        if (container.Overridden && container.ReasonCode is not null)
        {
            diagnostics.Add(new PlanDiagnostic(
                Code: $"container_upgraded_{container.ReasonCode}",
                Severity: PlanDiagnosticSeverity.Info,
                Parameters: new Dictionary<string, string>
                {
                    ["from"] = container.RequestedContainer ?? "auto",
                    ["to"] = container.ResolvedContainer ?? "mkv",
                }));
        }

        if (!isAudioOnly)
        {
            diagnostics.AddRange(ContainerResolver.CheckCodecCompatWarnings(
                container.ResolvedContainer,
                selectedVideo?.CodecFamily,
                selectedAudios.FirstOrDefault()?.CodecFamily));
        }

        // 6. Cover resolution
        if (!TryResolveCoverPlan(media, intent.Cover, allowEmbed: true, diagnostics, out CoverPlan coverPlan, out string? coverBlocked))
        {
            return CreateBlockedPlan(factsState, intent, coverBlocked!, diagnostics);
        }

        // 7. Post-process single-owner matrix & CLI spec
        IReadOnlyList<PostProcessStepPlan> postSteps = BuildPostProcessSteps(
            intent.DeliveryMode,
            container,
            subtitlePlan,
            coverPlan,
            intent.EmbedMetadata,
            intent.EmbedChapters,
            intent.LoudnessNormalize,
            selectedVideo?.HasBundledAudio == true);

        YtDlpCliSpec cliSpec = BuildCliSpec(
            intent,
            env,
            media is not null,
            videoPlan,
            audioPlan,
            subtitlePlan,
            coverPlan,
            clipPlan,
            container,
            selectedVideo,
            selectedAudios,
            preferredAudioLangs);

        bool isExecutable = qBlocked is null;
        PlanReceipt receipt = BuildReceipt(
            isExecutable,
            factsState,
            intent.DeliveryMode,
            videoPlan,
            selectedAudios.FirstOrDefault(),
            container.ResolvedExtension,
            subtitlePlan,
            coverPlan,
            clipPlan,
            diagnostics);

        return new ExecutionPlan(
            IsExecutable: isExecutable,
            RequiresFactsBeforeExecution: factsState == PlanFactsState.DeferredBlindPreset,
            BlockedReasonCode: qBlocked,
            FactsState: factsState,
            DeliveryMode: intent.DeliveryMode,
            Container: container,
            Video: videoPlan,
            Audio: audioPlan,
            Subtitles: subtitlePlan,
            Cover: coverPlan,
            Clip: clipPlan,
            QualityCheck: qualityCheck,
            CliSpec: cliSpec,
            PostProcessSteps: postSteps,
            Diagnostics: diagnostics,
            Receipt: receipt);
    }

    private static ExecutionPlan BuildCoverOnlyPlan(
        CanonicalMedia? media,
        EffectiveIntent intent,
        PlanFactsState factsState,
        List<PlanDiagnostic> diagnostics)
    {
        if (!TryResolveCoverPlan(media, intent.Cover, allowEmbed: false, diagnostics, out CoverPlan cover, out string? coverBlocked))
        {
            return CreateBlockedPlan(factsState, intent, coverBlocked!, diagnostics);
        }

        bool enabled = cover.Enabled;
        if (!enabled)
        {
            diagnostics.Add(new PlanDiagnostic(
                Code: "cover_only_disabled",
                Severity: PlanDiagnosticSeverity.Blocked,
                Parameters: new Dictionary<string, string>()));
            return CreateBlockedPlan(factsState, intent, "cover_only_disabled", diagnostics);
        }

        string ext = cover.OutputFormat == CoverOutputFormat.Original
            ? ResolveOriginalCoverExt(media, cover.SelectedCandidateId)
            : cover.OutputFormat.ToString().ToLowerInvariant();
        ContainerResolution container = new(ext, null, null, ext, false, null, false);
        VideoPlan video = new(false, null, null, null, null, null);
        AudioPlan audio = new(false, [], AudioSelectionStrategy.OriginalFirst, false, []);
        SubtitlePlan subs = CreateDisabledSubtitlePlan(intent.Subtitles);
        ClipPlan clip = new(false, null, null, null, null, false, false);
        QualityCheckResult qc = new(null, null, null, true, false);

        List<PostProcessStepPlan> steps =
        [
            new PostProcessStepPlan("cover_head_5kb_and_fetch", ActionOwner.AppDirectHttp, "cover_payload"),
            new PostProcessStepPlan("verify_and_commit", ActionOwner.AppStagingVerifier, "cover_payload"),
        ];

        YtDlpCliSpec cli = new(
            SkipDownload: true,
            FormatExpression: null,
            FormatSortArgs: [],
            MergeOutputFormat: null,
            AudioMultistreams: false,
            ExtractAudio: false,
            AudioFormat: null,
            AudioQuality: null,
            WriteSub: false,
            WriteAutoSub: false,
            SubLangs: [],
            EmbedSubs: false,
            ConvertSubs: null,
            WriteThumbnail: !cover.FetchSelectedCandidateDirectly,
            ConvertThumbnails: !cover.FetchSelectedCandidateDirectly && cover.OutputFormat != CoverOutputFormat.Original ? ext : null,
            EmbedChapters: false,
            NoEmbedMetadata: true,
            NoEmbedInfoJson: true,
            DownloadSections: null,
            ForceKeyframesAtCuts: false,
            RateLimitArg: FormatRateLimitArg(intent.RateLimitKiBps));

        PlanReceipt receipt = BuildReceipt(true, factsState, DeliveryMode.CoverOnly, video, null, ext, subs, cover, clip, diagnostics);
        return new ExecutionPlan(true, factsState == PlanFactsState.DeferredBlindPreset, null, factsState, DeliveryMode.CoverOnly, container, video, audio, subs, cover, clip, qc, cli, steps, diagnostics, receipt);
    }

    private static ExecutionPlan BuildSubtitleOnlyPlan(
        CanonicalMedia? media,
        EffectiveIntent intent,
        RuntimeCapabilities env,
        PlanFactsState factsState,
        List<PlanDiagnostic> diagnostics)
    {
        if (!TryResolveSubtitles(media, intent.Subtitles, env, allowEmbed: false, diagnostics, out SubtitlePlan subs, out string? subBlocked))
        {
            return CreateBlockedPlan(factsState, intent, subBlocked!, diagnostics);
        }

        string ext = subs.OutputFormat == SubtitleOutputFormat.Original
            ? "vtt"
            : subs.OutputFormat.ToString().ToLowerInvariant();
        ContainerResolution container = new(ext, null, null, ext, false, null, false);
        VideoPlan video = new(false, null, null, null, null, null);
        AudioPlan audio = new(false, [], AudioSelectionStrategy.OriginalFirst, false, []);
        CoverPlan cover = new(false, null, null, CoverOutputFormat.Original, false, false);
        ClipPlan clip = new(false, null, null, null, null, false, false);
        QualityCheckResult qc = new(null, null, null, true, false);

        List<PostProcessStepPlan> steps = subs.Enabled
            ?
            [
                new PostProcessStepPlan("subtitle_acquire", ActionOwner.YtDlpNative, "subtitle_payload"),
                new PostProcessStepPlan("subtitle_utf8_and_cue_verify", ActionOwner.AppStagingVerifier, "subtitle_payload"),
            ]
            : [];

        (bool writeSub, bool writeAutoSub) = ResolveWriteSubFlags(media, intent.Subtitles, subs);
        YtDlpCliSpec cli = new(
            SkipDownload: true,
            FormatExpression: null,
            FormatSortArgs: [],
            MergeOutputFormat: null,
            AudioMultistreams: false,
            ExtractAudio: false,
            AudioFormat: null,
            AudioQuality: null,
            WriteSub: writeSub,
            WriteAutoSub: writeAutoSub,
            SubLangs: subs.SubLangsArgs,
            EmbedSubs: false,
            ConvertSubs: subs.OutputFormat == SubtitleOutputFormat.Original ? null : ext,
            WriteThumbnail: false,
            ConvertThumbnails: null,
            EmbedChapters: false,
            NoEmbedMetadata: true,
            NoEmbedInfoJson: true,
            DownloadSections: null,
            ForceKeyframesAtCuts: false,
            RateLimitArg: FormatRateLimitArg(intent.RateLimitKiBps));

        PlanReceipt receipt = BuildReceipt(true, factsState, DeliveryMode.SubtitleOnly, video, null, ext, subs, cover, clip, diagnostics);
        return new ExecutionPlan(true, factsState == PlanFactsState.DeferredBlindPreset, null, factsState, DeliveryMode.SubtitleOnly, container, video, audio, subs, cover, clip, qc, cli, steps, diagnostics, receipt);
    }

    private static bool TrySelectVideoStream(
        CanonicalMedia media,
        VideoSelectionOverride videoOverride,
        bool preferSeekableProtocol,
        YouTubeSabrPolicy? sabrPolicy,
        List<PlanDiagnostic> diagnostics,
        out VideoStreamFact? selected,
        out string? blockedReason)
    {
        selected = null;
        blockedReason = null;

        if (media.VideoStreams.Count == 0)
        {
            diagnostics.Add(new PlanDiagnostic(
                Code: "no_video_streams_available",
                Severity: PlanDiagnosticSeverity.Blocked,
                Parameters: new Dictionary<string, string>()));
            blockedReason = "no_video_streams_available";
            return false;
        }

        if (videoOverride is VideoSelectionExplicit exp)
        {
            selected = media.VideoStreams.FirstOrDefault(v => string.Equals(v.FormatId, exp.FormatId, StringComparison.Ordinal));
            if (selected is null)
            {
                diagnostics.Add(new PlanDiagnostic(
                    Code: "explicit_stream_missing",
                    Severity: PlanDiagnosticSeverity.Blocked,
                    Parameters: new Dictionary<string, string>
                    {
                        ["dimension"] = "video",
                        ["formatId"] = exp.FormatId,
                    }));
                blockedReason = "explicit_stream_missing";
                return false;
            }

            return true;
        }

        List<VideoStreamFact> healthyVideos = media.VideoStreams
            .Where(v => !v.IsDamagedOrBroken && !v.IsMissingPot)
            .ToList();
        IEnumerable<VideoStreamFact> pool = healthyVideos.Count > 0 ? healthyVideos : media.VideoStreams;

        if (videoOverride is VideoSelectionAuto auto)
        {
            if (auto.MaxNominalTier is int cap)
            {
                List<VideoStreamFact> withinCap = pool.Where(v => v.NominalTier <= cap).ToList();
                if (withinCap.Count > 0)
                {
                    pool = withinCap;
                }
            }

            selected = pool
                .OrderByDescending(v => !v.IsDamagedOrBroken ? 1 : 0)
                .ThenByDescending(v => !v.IsMissingPot ? 1 : 0)
                .ThenByDescending(v => !v.HasMaybeDrm ? 1 : 0)
                .ThenByDescending(v => v.NominalTier)
                .ThenByDescending(v => auto.PreferredCodec is { } pc && v.CodecFamily == pc ? 1 : 0)
                .ThenByDescending(v => auto.PreferHdr && v.DynamicRange != DynamicRangeKind.Sdr && v.DynamicRange != DynamicRangeKind.Unknown ? 1 : 0)
                .ThenByDescending(v => v.Fps ?? 0)
                .ThenByDescending(v => YouTubeSabrModule.GetClipProtocolSortBonus(preferSeekableProtocol, v.Protocol, sabrPolicy))
                .ThenByDescending(v => v.VideoBitrateKbps ?? v.TotalBitrateKbps ?? 0)
                .FirstOrDefault();
            return selected is not null;
        }

        selected = pool
            .OrderByDescending(v => !v.IsDamagedOrBroken ? 1 : 0)
            .ThenByDescending(v => !v.IsMissingPot ? 1 : 0)
            .ThenByDescending(v => !v.HasMaybeDrm ? 1 : 0)
            .ThenByDescending(v => v.NominalTier)
            .ThenByDescending(v => YouTubeSabrModule.GetClipProtocolSortBonus(preferSeekableProtocol, v.Protocol, sabrPolicy))
            .ThenByDescending(v => v.VideoBitrateKbps ?? v.TotalBitrateKbps ?? 0)
            .FirstOrDefault();
        return selected is not null;
    }

    private static bool TrySelectAudioStreams(
        CanonicalMedia media,
        AudioSelectionOverride audioOverride,
        string? preferredContainerExt,
        List<PlanDiagnostic> diagnostics,
        out List<AudioStreamFact> selected,
        out List<AudioRankingEntry> rankingPreview,
        out string? blockedReason)
    {
        selected = [];
        rankingPreview = [];
        blockedReason = null;

        if (audioOverride is AudioSelectionExplicit exp)
        {
            foreach (string id in exp.FormatIds)
            {
                AudioStreamFact? match = media.AudioStreams.FirstOrDefault(a => string.Equals(a.FormatId, id, StringComparison.Ordinal));
                if (match is null)
                {
                    diagnostics.Add(new PlanDiagnostic(
                        Code: "explicit_stream_missing",
                        Severity: PlanDiagnosticSeverity.Blocked,
                        Parameters: new Dictionary<string, string>
                        {
                            ["dimension"] = "audio",
                            ["formatId"] = id,
                        }));
                    blockedReason = "explicit_stream_missing";
                    return false;
                }

                selected.Add(match);
            }

            return true;
        }

        if (audioOverride is AudioSelectionAuto auto)
        {
            AudioScoringContext ctx = new(
                PreferredContainerExt: preferredContainerExt,
                PreferredLangs: auto.PreferredLangs,
                Strategy: auto.Strategy,
                AllowDescriptive: auto.AllowDescriptive);

            IReadOnlyList<RankedAudioStream> ranked = AudioFormatScorer.Rank(media.AudioStreams, ctx);
            rankingPreview = ranked
                .Take(4)
                .Select(r => new AudioRankingEntry(
                    r.Stream.FormatId,
                    r.Stream.LanguageCode ?? "-",
                    r.Stream.Role,
                    r.Score))
                .ToList();

            if (ranked.Count > 0)
            {
                selected.Add(PickByQualityPreference(ranked, ranked[0], auto.Quality));
            }

            if (auto.EnableMultistreams && ranked.Count > 1)
            {
                // Multi-audio: keep the top-ranked track, then add the best track of every other
                // preferred language, one per language, so --audio-multistreams actually muxes them.
                HashSet<string> takenLangs = new(StringComparer.OrdinalIgnoreCase)
                {
                    Bcp47.Normalize(ranked[0].Stream.LanguageCode),
                };
                foreach (string pref in auto.PreferredLangs)
                {
                    string p = Bcp47.Normalize(pref);
                    if (p.Length == 0 || p is "orig" or "original")
                    {
                        continue;
                    }

                    // Do not pull a second macro variant (e.g. zh-Hant) when an already-selected
                    // track strictly satisfies this preference (e.g. zh-Hans).
                    if (selected.Any(s =>
                            (auto.AllowDescriptive || s.Role != AudioTrackRole.Descriptive)
                            && Bcp47.MatchTier(p, s.LanguageCode, maxTier: Bcp47.TierAlias) is not null))
                    {
                        continue;
                    }

                    RankedAudioStream? match = ranked.FirstOrDefault(r =>
                        (auto.AllowDescriptive || r.Stream.Role != AudioTrackRole.Descriptive)
                        && !takenLangs.Contains(Bcp47.Normalize(r.Stream.LanguageCode))
                        && Bcp47.MatchTier(p, r.Stream.LanguageCode, maxTier: Bcp47.TierMacro) is not null);
                    if (match is not null)
                    {
                        AudioStreamFact picked = PickByQualityPreference(ranked, match, auto.Quality);
                        selected.Add(picked);
                        takenLangs.Add(Bcp47.Normalize(picked.LanguageCode));
                    }
                }

                if (selected.Count == 1)
                {
                    diagnostics.Add(new PlanDiagnostic(
                        Code: "audio_multistream_single_language",
                        Severity: PlanDiagnosticSeverity.Info,
                        Parameters: new Dictionary<string, string>()));
                }
            }

            return true;
        }

        return true;
    }

    /// <summary>
    /// Upper bound used by <see cref="AudioQualityPreference.Standard"/>: nominal 128 kbps plus ~3% slack,
    /// because YouTube reports its 128k AAC stream (itag 140) as ~129.5 kbps.
    /// </summary>
    public const double StandardAudioBitrateCeilingKbps = 132;

    /// <summary>
    /// Applies the bitrate preference inside the anchor's same-language candidate pool. The pool is every
    /// ranked stream with the anchor's language whose score differs from the anchor's only by the bitrate
    /// term (same language rank, role tier, descriptive status and container affinity), so the
    /// language/role decision made by <see cref="AudioFormatScorer"/> is never overridden.
    /// </summary>
    private static AudioStreamFact PickByQualityPreference(
        IReadOnlyList<RankedAudioStream> ranked,
        RankedAudioStream anchor,
        AudioQualityPreference quality)
    {
        if (quality == AudioQualityPreference.Best)
        {
            return anchor.Stream;
        }

        long anchorClass = PreferenceClass(anchor);
        string anchorLang = Bcp47.Normalize(anchor.Stream.LanguageCode);
        List<AudioStreamFact> pool = ranked
            .Where(r => PreferenceClass(r) == anchorClass
                && string.Equals(Bcp47.Normalize(r.Stream.LanguageCode), anchorLang, StringComparison.Ordinal)
                && r.Stream.AudioBitrateKbps is > 0)
            .Select(r => r.Stream)
            .ToList();
        if (pool.Count == 0)
        {
            return anchor.Stream;
        }

        if (quality == AudioQualityPreference.Standard)
        {
            AudioStreamFact? withinCeiling = pool
                .Where(s => s.AudioBitrateKbps <= StandardAudioBitrateCeilingKbps)
                .OrderByDescending(s => s.AudioBitrateKbps)
                .FirstOrDefault();
            if (withinCeiling is not null)
            {
                return withinCeiling;
            }
        }

        // Compact, or Standard with nothing at/below the ceiling: lowest bitrate.
        return pool.OrderBy(s => s.AudioBitrateKbps).First();
    }

    private static long PreferenceClass(RankedAudioStream r) =>
        r.Score - (long)Math.Round(r.Stream.AudioBitrateKbps ?? 0);

    /// <summary>
    /// Blind (deferred, no facts) translation of <see cref="AudioQualityPreference"/> into the yt-dlp
    /// format expression. The audio selectors ("ba…") are rewritten rather than adding <c>-S</c> keys:
    /// user <c>-S</c> fields are prepended to yt-dlp's default sort order, so an <c>abr</c> key would
    /// out-rank resolution for <c>bv*</c> (a muxed low-res format with audio could beat video-only 4K).
    /// <list type="bullet">
    /// <item>Best: unchanged (<c>ba</c> = best audio by yt-dlp's default sort).</item>
    /// <item>Standard: every alternative <c>X+ba[f]</c> becomes <c>X+ba[f][abr&lt;=132]/X+wa[f]</c>, i.e. the
    /// highest bitrate at or below ~128 kbps for that language filter, else its lowest-bitrate track.</item>
    /// <item>Compact: <c>ba</c> becomes <c>wa</c> (worst audio = lowest bitrate) in every alternative.</item>
    /// </list>
    /// Alternatives without an audio selector (e.g. the muxed <c>b</c> fallback) are kept as they are.
    /// </summary>
    private static string ApplyAudioQualityToFormat(string formatExpression, AudioQualityPreference quality)
    {
        if (quality == AudioQualityPreference.Best || string.IsNullOrWhiteSpace(formatExpression))
        {
            return formatExpression;
        }

        string ceiling = StandardAudioBitrateCeilingKbps.ToString(CultureInfo.InvariantCulture);
        List<string> output = [];
        foreach (string alt in formatExpression.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = alt.Split('+');
            if (!parts.Any(IsBestAudioSelector))
            {
                AddDistinct(output, alt);
                continue;
            }

            if (quality == AudioQualityPreference.Standard)
            {
                AddDistinct(output, string.Join('+', parts.Select(p => IsBestAudioSelector(p) ? $"{p}[abr<={ceiling}]" : p)));
            }

            AddDistinct(output, string.Join('+', parts.Select(p => IsBestAudioSelector(p) ? "wa" + p[2..] : p)));
        }

        return string.Join('/', output);

        static bool IsBestAudioSelector(string part) =>
            part.StartsWith("ba", StringComparison.Ordinal) && (part.Length == 2 || part[2] == '[');

        static void AddDistinct(List<string> list, string item)
        {
            if (!list.Contains(item, StringComparer.Ordinal))
            {
                list.Add(item);
            }
        }
    }

    private static bool TryResolveSubtitles(
        CanonicalMedia? media,
        SubtitleSelectionOverride subOverride,
        RuntimeCapabilities env,
        bool allowEmbed,
        List<PlanDiagnostic> diagnostics,
        out SubtitlePlan plan,
        out string? blockedReason)
    {
        blockedReason = null;
        if (subOverride is SubtitleSelectionDisabled or SubtitleSelectionInherit)
        {
            plan = CreateDisabledSubtitlePlan(subOverride);
            return true;
        }

        if (subOverride is SubtitleSelectionExplicit exp)
        {
            bool effectiveEmbed = allowEmbed && exp.Embed;
            bool effectiveKeepExternal = allowEmbed ? exp.KeepExternal : true;

            if (exp.TrackIds.Count == 0)
            {
                plan = new SubtitlePlan(false, SubtitleResolutionMode.Disabled, [], [], [], exp.OutputFormat, effectiveEmbed, effectiveKeepExternal);
                return true;
            }

            if (allowEmbed && !effectiveEmbed && !effectiveKeepExternal)
            {
                diagnostics.Add(new PlanDiagnostic(
                    Code: "subtitle_delivery_target_unset",
                    Severity: PlanDiagnosticSeverity.Blocked,
                    Parameters: new Dictionary<string, string>()));
                blockedReason = "subtitle_delivery_target_unset";
                plan = CreateDisabledSubtitlePlan(subOverride);
                return false;
            }

            if (media is null)
            {
                diagnostics.Add(new PlanDiagnostic(
                    Code: "explicit_stream_requires_media",
                    Severity: PlanDiagnosticSeverity.Blocked,
                    Parameters: new Dictionary<string, string> { ["dimension"] = "subtitles" }));
                blockedReason = "explicit_stream_requires_media";
                plan = CreateDisabledSubtitlePlan(subOverride);
                return false;
            }

            List<SubtitleTrackFact> matchedTracks = [];
            foreach (string trackId in exp.TrackIds)
            {
                SubtitleTrackFact? found = media.SubtitleTracks.FirstOrDefault(t => string.Equals(t.TrackId, trackId, StringComparison.Ordinal));
                if (found is null)
                {
                    diagnostics.Add(new PlanDiagnostic(
                        Code: "explicit_subtitle_missing",
                        Severity: PlanDiagnosticSeverity.Blocked,
                        Parameters: new Dictionary<string, string> { ["trackId"] = trackId }));
                    blockedReason = "explicit_subtitle_missing";
                    plan = CreateDisabledSubtitlePlan(subOverride);
                    return false;
                }

                matchedTracks.Add(found);
            }

            WarnIfAutoTranslatedWithoutPot(matchedTracks, env, diagnostics);

            List<string> subLangs = matchedTracks.Select(t => t.ExtractorLangKey).Distinct(StringComparer.Ordinal).ToList();
            plan = new SubtitlePlan(
                Enabled: true,
                ResolutionMode: SubtitleResolutionMode.ExactTracks,
                SelectedTrackIds: matchedTracks.Select(t => t.TrackId).ToList(),
                SubLangsArgs: subLangs,
                MissedLanguagePrefs: [],
                OutputFormat: exp.OutputFormat,
                Embed: effectiveEmbed,
                KeepExternal: effectiveKeepExternal);
            return true;
        }

        if (subOverride is SubtitleSelectionAuto auto)
        {
            bool effectiveEmbed = allowEmbed && auto.Embed;
            bool effectiveKeepExternal = allowEmbed ? auto.KeepExternal : true;

            if (allowEmbed && !effectiveEmbed && !effectiveKeepExternal)
            {
                diagnostics.Add(new PlanDiagnostic(
                    Code: "subtitle_delivery_target_unset",
                    Severity: PlanDiagnosticSeverity.Blocked,
                    Parameters: new Dictionary<string, string>()));
                blockedReason = "subtitle_delivery_target_unset";
                plan = CreateDisabledSubtitlePlan(subOverride);
                return false;
            }

            if (auto.PreferredLangs.Count == 0)
            {
                plan = new SubtitlePlan(false, SubtitleResolutionMode.Disabled, [], [], [], auto.OutputFormat, effectiveEmbed, effectiveKeepExternal);
                return true;
            }

            if (media is null)
            {
                List<string> patterns = auto.PreferredLangs
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(Bcp47.ToSubLangsPattern)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (auto.SourcePolicy == SubtitleSourcePolicy.ManualAndAsr)
                {
                    diagnostics.Add(new PlanDiagnostic(
                        Code: "subtitle_asr_deferred_until_facts",
                        Severity: PlanDiagnosticSeverity.Info,
                        Parameters: new Dictionary<string, string>()));
                }

                if (auto.SourcePolicy == SubtitleSourcePolicy.All && !(env.PotEnabled && env.PotReady))
                {
                    diagnostics.Add(new PlanDiagnostic(
                        Code: "subtitle_auto_translated_pot_off_429_risk",
                        Severity: PlanDiagnosticSeverity.Warning,
                        Parameters: new Dictionary<string, string>(),
                        SuggestedActionCode: "enable_pot"));
                }

                plan = new SubtitlePlan(
                    Enabled: patterns.Count > 0,
                    ResolutionMode: patterns.Count > 0 ? SubtitleResolutionMode.PatternFallback : SubtitleResolutionMode.Disabled,
                    SelectedTrackIds: [],
                    SubLangsArgs: patterns,
                    MissedLanguagePrefs: [],
                    OutputFormat: auto.OutputFormat,
                    Embed: effectiveEmbed,
                    KeepExternal: effectiveKeepExternal);
                return true;
            }

            List<SubtitleTrackFact> filtered = media.SubtitleTracks
                .Where(t => auto.SourcePolicy switch
                {
                    SubtitleSourcePolicy.ManualOnly => t.SourceKind == SubtitleSourceKind.Manual,
                    SubtitleSourcePolicy.ManualAndAsr => t.SourceKind != SubtitleSourceKind.AutoTranslated,
                    _ => true,
                })
                .OrderBy(t => t.QualityRank)
                .ToList();

            Dictionary<string, SubtitleTrackFact> byKey = new(StringComparer.Ordinal);
            List<string> availableKeysOrdered = [];
            foreach (SubtitleTrackFact t in filtered)
            {
                if (byKey.TryAdd(t.ExtractorLangKey, t))
                {
                    availableKeysOrdered.Add(t.ExtractorLangKey);
                }
            }

            (IReadOnlyList<string> matchedKeys, IReadOnlyList<string> missed) = Bcp47.ResolveRequested(
                auto.PreferredLangs,
                availableKeysOrdered,
                perPrefLimit: 1);

            List<SubtitleTrackFact> chosen = matchedKeys.Select(k => byKey[k]).ToList();
            if (auto.MaxLanguages is > 0 && chosen.Count > auto.MaxLanguages.Value)
            {
                chosen = chosen.Take(auto.MaxLanguages.Value).ToList();
            }

            if (missed.Count > 0)
            {
                diagnostics.Add(new PlanDiagnostic(
                    Code: "subtitle_missed_languages",
                    Severity: chosen.Count == 0 ? PlanDiagnosticSeverity.Warning : PlanDiagnosticSeverity.Info,
                    Parameters: new Dictionary<string, string>
                    {
                        ["missed"] = string.Join(",", missed),
                    }));
            }

            if (chosen.Count == 0)
            {
                plan = new SubtitlePlan(
                    Enabled: false,
                    ResolutionMode: SubtitleResolutionMode.NoMatch,
                    SelectedTrackIds: [],
                    SubLangsArgs: [],
                    MissedLanguagePrefs: missed,
                    OutputFormat: auto.OutputFormat,
                    Embed: effectiveEmbed,
                    KeepExternal: effectiveKeepExternal);
                return true;
            }

            WarnIfAutoTranslatedWithoutPot(chosen, env, diagnostics);

            plan = new SubtitlePlan(
                Enabled: true,
                ResolutionMode: SubtitleResolutionMode.ExactTracks,
                SelectedTrackIds: chosen.Select(t => t.TrackId).ToList(),
                SubLangsArgs: chosen.Select(t => t.ExtractorLangKey).ToList(),
                MissedLanguagePrefs: missed,
                OutputFormat: auto.OutputFormat,
                Embed: effectiveEmbed,
                KeepExternal: effectiveKeepExternal);
            return true;
        }

        plan = CreateDisabledSubtitlePlan(subOverride);
        return true;
    }

    private static void WarnIfAutoTranslatedWithoutPot(
        IEnumerable<SubtitleTrackFact> tracks,
        RuntimeCapabilities env,
        List<PlanDiagnostic> diagnostics)
    {
        if (!(env.PotEnabled && env.PotReady) && tracks.Any(t => t.SourceKind == SubtitleSourceKind.AutoTranslated))
        {
            diagnostics.Add(new PlanDiagnostic(
                Code: "subtitle_auto_translated_pot_off_429_risk",
                Severity: PlanDiagnosticSeverity.Warning,
                Parameters: new Dictionary<string, string>(),
                SuggestedActionCode: "enable_pot"));
        }
    }

    private static bool TryResolveCoverPlan(
        CanonicalMedia? media,
        CoverSelectionOverride coverOverride,
        bool allowEmbed,
        List<PlanDiagnostic> diagnostics,
        out CoverPlan cover,
        out string? blockedReason)
    {
        blockedReason = null;
        if (coverOverride is CoverSelectionDisabled or CoverSelectionInherit)
        {
            cover = new CoverPlan(false, null, null, CoverOutputFormat.Jpg, false, false);
            return true;
        }

        if (coverOverride is CoverSelectionExplicit exp)
        {
            if (media is null)
            {
                diagnostics.Add(new PlanDiagnostic(
                    Code: "explicit_stream_requires_media",
                    Severity: PlanDiagnosticSeverity.Blocked,
                    Parameters: new Dictionary<string, string> { ["dimension"] = "cover" }));
                blockedReason = "explicit_stream_requires_media";
                cover = new CoverPlan(false, null, null, exp.OutputFormat, false, false);
                return false;
            }

            ThumbnailCandidate? chosen = media.Thumbnails.FirstOrDefault(
                t => string.Equals(t.CandidateId, exp.CandidateId, StringComparison.Ordinal));
            if (chosen is null)
            {
                diagnostics.Add(new PlanDiagnostic(
                    Code: "explicit_cover_missing",
                    Severity: PlanDiagnosticSeverity.Blocked,
                    Parameters: new Dictionary<string, string> { ["candidateId"] = exp.CandidateId }));
                blockedReason = "explicit_cover_missing";
                cover = new CoverPlan(false, null, null, exp.OutputFormat, false, false);
                return false;
            }

            cover = new CoverPlan(
                Enabled: true,
                SelectedCandidateId: chosen.CandidateId,
                CandidateUrl: chosen.Url,
                OutputFormat: exp.OutputFormat,
                Embed: allowEmbed && exp.Embed,
                SaveExternal: allowEmbed ? exp.SaveExternal : true,
                FetchSelectedCandidateDirectly: true);
            return true;
        }

        if (coverOverride is CoverSelectionAuto auto)
        {
            IReadOnlyList<ThumbnailCandidate> sorted = media is not null
                ? CanonicalMediaMapper.SortThumbnails(
                    media.Thumbnails.Where(t => t.ProbeState is not ThumbnailProbeState.PlaceholderTooSmall and not ThumbnailProbeState.NotFound))
                : [];
            ThumbnailCandidate? best = sorted.FirstOrDefault();

            cover = new CoverPlan(
                Enabled: allowEmbed ? (auto.Embed || auto.SaveExternal) : true,
                SelectedCandidateId: best?.CandidateId,
                CandidateUrl: best?.Url,
                OutputFormat: auto.OutputFormat,
                Embed: allowEmbed && auto.Embed,
                SaveExternal: allowEmbed ? auto.SaveExternal : true,
                FetchSelectedCandidateDirectly: !allowEmbed && best is not null);
            return true;
        }

        cover = new CoverPlan(false, null, null, CoverOutputFormat.Jpg, false, false);
        return true;
    }

    private static string ResolveOriginalCoverExt(CanonicalMedia? media, string? selectedCandidateId)
    {
        ThumbnailCandidate? cand = media?.Thumbnails.FirstOrDefault(
            t => string.Equals(t.CandidateId, selectedCandidateId, StringComparison.Ordinal))
            ?? media?.Thumbnails.FirstOrDefault();
        return cand?.Ext?.TrimStart('.').ToLowerInvariant() switch
        {
            "png" => "png",
            "webp" => "webp",
            "jpeg" or "jpg" => "jpg",
            _ => "jpg",
        };
    }

    private static ClipPlan BuildClipPlan(
        EffectiveIntent intent,
        double? mediaDurationSeconds,
        List<PlanDiagnostic> diagnostics,
        out string? blockedReason)
    {
        blockedReason = null;
        if (intent.ClipSection is not ClipSectionExplicit exp)
        {
            return new ClipPlan(false, null, null, null, null, false, false);
        }

        if (exp.StartSeconds < 0 || exp.EndSeconds <= exp.StartSeconds || double.IsNaN(exp.StartSeconds) || double.IsNaN(exp.EndSeconds))
        {
            diagnostics.Add(new PlanDiagnostic(
                Code: "invalid_clip_range",
                Severity: PlanDiagnosticSeverity.Blocked,
                Parameters: new Dictionary<string, string>
                {
                    ["start"] = exp.StartSeconds.ToString(CultureInfo.InvariantCulture),
                    ["end"] = exp.EndSeconds.ToString(CultureInfo.InvariantCulture),
                }));
            blockedReason = "invalid_clip_range";
            return new ClipPlan(false, null, null, null, null, false, false);
        }

        // Half a second of slack absorbs rounding between the timeline slider and yt-dlp's duration.
        if (mediaDurationSeconds is double duration && duration > 0 && exp.StartSeconds >= duration)
        {
            diagnostics.Add(new PlanDiagnostic(
                Code: "clip_range_exceeds_duration",
                Severity: PlanDiagnosticSeverity.Blocked,
                Parameters: new Dictionary<string, string>
                {
                    ["start"] = exp.StartSeconds.ToString(CultureInfo.InvariantCulture),
                    ["end"] = exp.EndSeconds.ToString(CultureInfo.InvariantCulture),
                    ["duration"] = duration.ToString(CultureInfo.InvariantCulture),
                }));
            blockedReason = "clip_range_exceeds_duration";
            return new ClipPlan(false, null, null, null, null, false, false);
        }

        double endSeconds = exp.EndSeconds;
        if (mediaDurationSeconds is double total && total > 0 && endSeconds > total + 0.5)
        {
            endSeconds = total;
            diagnostics.Add(new PlanDiagnostic(
                Code: "clip_end_clamped_to_duration",
                Severity: PlanDiagnosticSeverity.Info,
                Parameters: new Dictionary<string, string>
                {
                    ["requestedEnd"] = exp.EndSeconds.ToString(CultureInfo.InvariantCulture),
                    ["duration"] = total.ToString(CultureInfo.InvariantCulture),
                }));
        }

        bool precise = exp.Mode == ClipPrecisionMode.Precise;
        string sectionArg = $"*{FormatSectionTimestamp(exp.StartSeconds)}-{FormatSectionTimestamp(endSeconds)}";
        return new ClipPlan(
            Enabled: true,
            StartSeconds: exp.StartSeconds,
            EndSeconds: endSeconds,
            Mode: exp.Mode,
            DownloadSectionsArg: sectionArg,
            ForceKeyframesAtCuts: precise,
            RequiresGlobalPreciseSlot: precise);
    }

    private static string FormatSectionTimestamp(double seconds)
    {
        TimeSpan ts = TimeSpan.FromSeconds(seconds);
        int totalHours = (int)ts.TotalHours;
        return ts.Milliseconds > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{totalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}.{ts.Milliseconds:D3}")
            : string.Create(CultureInfo.InvariantCulture, $"{totalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}");
    }

    private static QualityCheckResult EvaluateQualityCheck(
        CanonicalMedia? media,
        EffectiveIntent intent,
        RuntimeCapabilities env,
        VideoPlan videoPlan,
        bool includeVideo,
        YouTubeSabrPolicy? sabrPolicy,
        List<PlanDiagnostic> diagnostics,
        out string? blockedReason)
    {
        blockedReason = null;
        int? floor = includeVideo ? intent.MinAcceptableNominalTier : null;
        if (media is null)
        {
            if (floor is int deferredFloor)
            {
                // Blind plans are previews; the floor is enforced when the executor re-resolves with facts.
                diagnostics.Add(new PlanDiagnostic(
                    Code: "quality_floor_deferred_until_facts",
                    Severity: PlanDiagnosticSeverity.Info,
                    Parameters: new Dictionary<string, string>
                    {
                        ["floorTier"] = deferredFloor.ToString(CultureInfo.InvariantCulture),
                    }));
            }

            return new QualityCheckResult(videoPlan.TargetNominalTier, null, floor, PassedFloor: true, ShowRestricted720pBanner: false);
        }

        int maxAvailable = media.MaxNominalVideoTier;
        bool effectivePotReady = env.PotEnabled && env.PotReady;
        bool hasRestrictionSignal = YouTubeSabrModule.HasSabrRestrictionSignal(media, env, sabrPolicy)
            || media.HasMissingPotStreams
            || !effectivePotReady;
        bool restricted720 = includeVideo
            && media.Summary.Platform == PlatformKind.Youtube
            && maxAvailable is > 0 and <= 720
            && hasRestrictionSignal;

        if (restricted720)
        {
            string? suggested = !effectivePotReady
                && (env.HasAccountCredential || !YouTubeSabrModule.IsPrimaryRestrictionFromAccountlessSabr(media, sabrPolicy))
                ? "enable_pot"
                : env.IsAnonymousMode && env.HasAccountCredential
                    ? "exit_guest_mode"
                    : !env.HasAccountCredential
                        ? "login_youtube"
                        : null;

            diagnostics.Add(new PlanDiagnostic(
                Code: "restricted_720p_hint",
                Severity: PlanDiagnosticSeverity.Restricted,
                Parameters: new Dictionary<string, string>
                {
                    ["maxTier"] = maxAvailable.ToString(CultureInfo.InvariantCulture),
                },
                SuggestedActionCode: suggested));
        }

        bool passedFloor = true;
        if (floor is int minFloor && maxAvailable > 0 && maxAvailable < minFloor)
        {
            passedFloor = false;
            blockedReason = "quality_below_floor";
            diagnostics.Add(new PlanDiagnostic(
                Code: "quality_below_floor_blocked",
                Severity: PlanDiagnosticSeverity.Blocked,
                Parameters: new Dictionary<string, string>
                {
                    ["floorTier"] = minFloor.ToString(CultureInfo.InvariantCulture),
                    ["maxAvailableTier"] = maxAvailable.ToString(CultureInfo.InvariantCulture),
                },
                SuggestedActionCode: "relax_quality_floor"));
        }

        return new QualityCheckResult(
            TargetNominalTier: videoPlan.TargetNominalTier,
            MaxAvailableNominalTier: maxAvailable > 0 ? maxAvailable : null,
            MinAcceptableFloorTier: floor,
            PassedFloor: passedFloor,
            ShowRestricted720pBanner: restricted720);
    }

    private static IReadOnlyList<PostProcessStepPlan> BuildPostProcessSteps(
        DeliveryMode mode,
        ContainerResolution container,
        SubtitlePlan subtitles,
        CoverPlan cover,
        bool embedMetadata,
        bool embedChapters,
        bool loudnorm,
        bool videoHasBundledAudio)
    {
        List<PostProcessStepPlan> steps = [];
        // Unknown audio-only extension (blind best_original) must not be routed to the MKV metadata writer.
        string resolvedExt = (container.ResolvedExtension ?? (mode == DeliveryMode.AudioOnly ? "audio" : "mkv")).ToLowerInvariant();

        if (mode == DeliveryMode.VideoWithAudio && !videoHasBundledAudio)
        {
            steps.Add(new PostProcessStepPlan("merge_mux", ActionOwner.YtDlpNative, resolvedExt));
        }

        if (subtitles.Enabled && subtitles.ResolutionMode is SubtitleResolutionMode.ExactTracks or SubtitleResolutionMode.PatternFallback)
        {
            steps.Add(new PostProcessStepPlan("subtitle_acquire_or_embed", ActionOwner.YtDlpNative, "subtitle_payload"));
            if (subtitles.Embed && !subtitles.KeepExternal)
            {
                steps.Add(new PostProcessStepPlan("cleanup_external_subtitles_after_verified_embed", ActionOwner.AppStagingVerifier, "subtitle_payload"));
            }
        }

        if (embedChapters)
        {
            steps.Add(new PostProcessStepPlan("embed_chapters", ActionOwner.YtDlpNative, resolvedExt));
        }

        if (cover.Enabled)
        {
            steps.Add(cover.FetchSelectedCandidateDirectly
                ? new PostProcessStepPlan("fetch_selected_cover_candidate", ActionOwner.AppDirectHttp, "cover_payload")
                : new PostProcessStepPlan("acquire_thumbnail", ActionOwner.YtDlpNative, "cover_payload"));
        }

        if (mode == DeliveryMode.AudioOnly && loudnorm)
        {
            steps.Add(new PostProcessStepPlan("loudnorm_r128", ActionOwner.AppFfmpegLoudnorm, resolvedExt));
        }

        if (embedMetadata || cover.Embed)
        {
            ActionOwner metaOwner = resolvedExt switch
            {
                "mp4" or "m4a" or "mov" or "m4v" => ActionOwner.AppAtomicParsley,
                "mkv" or "webm" => ActionOwner.AppFfmpegMetadata,
                _ => ActionOwner.AppAtlNet,
            };

            steps.Add(new PostProcessStepPlan("embed_cover_and_metadata", metaOwner, resolvedExt));

            if (metaOwner == ActionOwner.AppAtomicParsley)
            {
                steps.Add(new PostProcessStepPlan("verify_mp4_atoms_readback", ActionOwner.AppAtlNet, resolvedExt));
                steps.Add(new PostProcessStepPlan("verify_ffprobe_hdr_boxes", ActionOwner.AppStagingVerifier, resolvedExt));
            }
        }

        steps.Add(new PostProcessStepPlan("commit_manifest", ActionOwner.AppStagingVerifier, resolvedExt));
        return steps;
    }

    private static YtDlpCliSpec BuildCliSpec(
        EffectiveIntent intent,
        RuntimeCapabilities env,
        bool hasResolvedMedia,
        VideoPlan video,
        AudioPlan audio,
        SubtitlePlan subtitles,
        CoverPlan cover,
        ClipPlan clip,
        ContainerResolution container,
        VideoStreamFact? selectedVideo,
        IReadOnlyList<AudioStreamFact> selectedAudios,
        IReadOnlyList<string> preferredAudioLangs)
    {
        bool isAudioOnly = intent.DeliveryMode == DeliveryMode.AudioOnly;

        string? formatExpr;
        List<string> sortArgs = [];
        AudioQualityPreference audioQuality = intent.Audio is AudioSelectionAuto autoQuality
            ? autoQuality.Quality
            : AudioQualityPreference.Best;

        if (hasResolvedMedia)
        {
            if (isAudioOnly)
            {
                formatExpr = selectedAudios.Count > 0
                    ? selectedAudios[0].FormatId
                    : "ba/b";
            }
            else if (selectedVideo is not null && audio.Enabled && !selectedVideo.HasBundledAudio && selectedAudios.Count > 0)
            {
                formatExpr = $"{selectedVideo.FormatId}+{string.Join('+', selectedAudios.Select(a => a.FormatId))}";
            }
            else if (selectedVideo is not null)
            {
                formatExpr = selectedVideo.FormatId;
            }
            else
            {
                formatExpr = null;
            }
        }
        else
        {
            if (isAudioOnly)
            {
                formatExpr = Bcp47.InjectAudioPreferencesIntoFormat(
                    "ba/b",
                    preferredAudioLangs,
                    audio.Strategy,
                    multistreams: false);
                formatExpr = ApplyAudioQualityToFormat(formatExpr, audioQuality);
            }
            else
            {
                string rawBase = audio.Enabled ? "bv*+ba/b" : "bv*";
                formatExpr = audio.Enabled
                    ? Bcp47.InjectAudioPreferencesIntoFormat(rawBase, preferredAudioLangs, audio.Strategy, multistreams: false)
                    : rawBase;

                if (audio.Enabled && audio.UseMultistreams)
                {
                    // "ba" always selects a single track, even with --audio-multistreams. Ask for one
                    // audio per preferred language first; the single-track chain is the fallback.
                    List<string> langs = preferredAudioLangs
                        .Select(Bcp47.Canonicalize)
                        .Where(l => l.Length > 0 && Bcp47.IsSafeTag(l) && !Bcp47.Normalize(l).StartsWith("orig", StringComparison.Ordinal))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (langs.Count >= 2)
                    {
                        string multi = "bv*+" + string.Join('+', langs.Select(l => $"ba[language^={l}]"));
                        formatExpr = $"{multi}/{formatExpr}";
                    }
                }

                if (audio.Enabled)
                {
                    formatExpr = ApplyAudioQualityToFormat(formatExpr, audioQuality);
                }

                if (intent.Video is VideoSelectionAuto va)
                {
                    if (va.MaxNominalTier is int cap)
                    {
                        sortArgs.Add($"res:{cap}");
                    }

                    if (va.PreferredCodec is { } pc && pc != VideoCodecFamily.Unknown)
                    {
                        sortArgs.Add($"vcodec:{pc.ToString().ToLowerInvariant()}");
                    }

                    if (va.PreferHdr)
                    {
                        sortArgs.Add("hdr:12");
                    }
                }
            }
        }

        (string? extractAudioFmt, string? extractAudioQuality) = isAudioOnly
            ? MapAudioExtractArgs(intent.AudioExtractPreset)
            : (null, null);

        (bool writeSub, bool writeAutoSub) = ResolveWriteSubFlagsFromPlan(intent.Subtitles, subtitles, hasResolvedMedia);

        return new YtDlpCliSpec(
            SkipDownload: false,
            FormatExpression: formatExpr,
            FormatSortArgs: sortArgs,
            MergeOutputFormat: container.ResolvedContainer,
            AudioMultistreams: audio.UseMultistreams,
            ExtractAudio: isAudioOnly,
            AudioFormat: extractAudioFmt,
            AudioQuality: extractAudioQuality,
            WriteSub: writeSub,
            WriteAutoSub: writeAutoSub,
            SubLangs: subtitles.SubLangsArgs,
            EmbedSubs: subtitles.Enabled && subtitles.Embed,
            ConvertSubs: subtitles.Enabled && subtitles.OutputFormat != SubtitleOutputFormat.Original
                ? subtitles.OutputFormat.ToString().ToLowerInvariant()
                : null,
            // An explicitly picked candidate is fetched by the app; --write-thumbnail would make
            // yt-dlp download its own choice instead.
            WriteThumbnail: cover.Enabled && !cover.FetchSelectedCandidateDirectly,
            ConvertThumbnails: cover.Enabled && !cover.FetchSelectedCandidateDirectly && cover.OutputFormat != CoverOutputFormat.Original
                ? cover.OutputFormat.ToString().ToLowerInvariant()
                : null,
            EmbedChapters: intent.EmbedChapters,
            NoEmbedMetadata: true,
            NoEmbedInfoJson: true,
            DownloadSections: clip.DownloadSectionsArg,
            ForceKeyframesAtCuts: clip.ForceKeyframesAtCuts,
            RateLimitArg: FormatRateLimitArg(intent.RateLimitKiBps));
    }

    private static (bool WriteSub, bool WriteAutoSub) ResolveWriteSubFlagsFromPlan(
        SubtitleSelectionOverride subOverride,
        SubtitlePlan plan,
        bool hasResolvedMedia)
    {
        if (!plan.Enabled || plan.ResolutionMode is SubtitleResolutionMode.Disabled or SubtitleResolutionMode.NoMatch)
        {
            return (false, false);
        }

        if (hasResolvedMedia && plan.ResolutionMode == SubtitleResolutionMode.ExactTracks)
        {
            bool anyManual = plan.SelectedTrackIds.Any(id => id.StartsWith("manual:", StringComparison.Ordinal));
            bool anyAuto = plan.SelectedTrackIds.Any(id =>
                id.StartsWith("asr:", StringComparison.Ordinal) || id.StartsWith("auto_translated:", StringComparison.Ordinal));
            return (anyManual, anyAuto);
        }

        if (subOverride is SubtitleSelectionAuto auto)
        {
            // Without facts a language pattern cannot tell ASR from auto-translated tracks
            // (e.g. "zh-Hans(-.+)?" also matches "zh-Hans-ja"), so automatic captions are only
            // requested blind when the user explicitly allows translated tracks.
            return (true, auto.SourcePolicy == SubtitleSourcePolicy.All);
        }

        return (true, true);
    }

    private static (bool WriteSub, bool WriteAutoSub) ResolveWriteSubFlags(
        CanonicalMedia? media,
        SubtitleSelectionOverride subOverride,
        SubtitlePlan plan) =>
        ResolveWriteSubFlagsFromPlan(subOverride, plan, media is not null);

    private static (string Format, string Quality) MapAudioExtractArgs(AudioExtractPreset preset) => preset switch
    {
        AudioExtractPreset.BestOriginal => ("best", "0"),
        AudioExtractPreset.Mp3320 => ("mp3", "320K"),
        AudioExtractPreset.Mp3192 => ("mp3", "192K"),
        AudioExtractPreset.Mp3V0 => ("mp3", "0"),
        AudioExtractPreset.Aac256 => ("m4a", "256K"),
        AudioExtractPreset.Flac => ("flac", "0"),
        AudioExtractPreset.Opus128 => ("opus", "128K"),
        AudioExtractPreset.Wav => ("wav", "0"),
        _ => ("mp3", "320K"),
    };

    private static string? FormatRateLimitArg(int? rateLimitKiBps) =>
        rateLimitKiBps is > 0 ? $"{rateLimitKiBps.Value}K" : null;

    private static SubtitlePlan CreateDisabledSubtitlePlan(SubtitleSelectionOverride subOverride)
    {
        SubtitleOutputFormat fmt = subOverride switch
        {
            SubtitleSelectionAuto a => a.OutputFormat,
            SubtitleSelectionExplicit e => e.OutputFormat,
            _ => SubtitleOutputFormat.Srt,
        };
        return new SubtitlePlan(false, SubtitleResolutionMode.Disabled, [], [], [], fmt, false, false);
    }

    private static ExecutionPlan CreateBlockedPlan(
        PlanFactsState factsState,
        EffectiveIntent intent,
        string blockedReasonCode,
        IReadOnlyList<PlanDiagnostic> diagnostics)
    {
        ContainerResolution emptyContainer = new(null, null, null, null, false, null, false);
        VideoPlan emptyVideo = new(false, null, null, null, null, null);
        AudioPlan emptyAudio = new(false, [], AudioSelectionStrategy.OriginalFirst, false, []);
        SubtitlePlan emptySub = CreateDisabledSubtitlePlan(intent.Subtitles);
        CoverPlan emptyCover = new(false, null, null, CoverOutputFormat.Jpg, false, false);
        ClipPlan emptyClip = new(false, null, null, null, null, false, false);
        QualityCheckResult qc = new(null, null, intent.MinAcceptableNominalTier, PassedFloor: false, ShowRestricted720pBanner: false);
        YtDlpCliSpec emptyCli = new(false, null, [], null, false, false, null, null, false, false, [], false, null, false, null, false, true, true, null, false, null);
        PlanReceipt receipt = BuildReceipt(false, factsState, intent.DeliveryMode, emptyVideo, null, null, emptySub, emptyCover, emptyClip, diagnostics);

        return new ExecutionPlan(
            IsExecutable: false,
            RequiresFactsBeforeExecution: factsState == PlanFactsState.DeferredBlindPreset,
            BlockedReasonCode: blockedReasonCode,
            FactsState: factsState,
            DeliveryMode: intent.DeliveryMode,
            Container: emptyContainer,
            Video: emptyVideo,
            Audio: emptyAudio,
            Subtitles: emptySub,
            Cover: emptyCover,
            Clip: emptyClip,
            QualityCheck: qc,
            CliSpec: emptyCli,
            PostProcessSteps: [],
            Diagnostics: diagnostics,
            Receipt: receipt);
    }

    private static PlanReceipt BuildReceipt(
        bool isExecutable,
        PlanFactsState factsState,
        DeliveryMode mode,
        VideoPlan video,
        AudioStreamFact? primaryAudio,
        string? resolvedExt,
        SubtitlePlan subtitles,
        CoverPlan cover,
        ClipPlan clip,
        IReadOnlyList<PlanDiagnostic> diagnostics)
    {
        string? videoLabel = video.Enabled && video.SelectedNominalTier is int tier
            ? $"{tier}p {video.SelectedCodecLabel ?? string.Empty}".Trim()
            : null;

        string? audioLabel = primaryAudio is not null
            ? $"{primaryAudio.LanguageCode ?? "und"} · {primaryAudio.CodecFamily.ToString().ToLowerInvariant()}"
            : null;

        IReadOnlyList<PlanDiagnostic> nonInfo = diagnostics
            .Where(d => d.Severity != PlanDiagnosticSeverity.Info)
            .ToList();

        return new PlanReceipt(
            IsExecutable: isExecutable,
            RequiresFactsBeforeExecution: factsState == PlanFactsState.DeferredBlindPreset,
            FactsState: factsState,
            DeliveryMode: mode,
            PrimaryVideoLabel: videoLabel,
            PrimaryAudioLabel: audioLabel,
            ResolvedExtension: resolvedExt,
            SubtitleCount: subtitles.Enabled ? subtitles.SubLangsArgs.Count : 0,
            EmbedSubtitles: subtitles.Enabled && subtitles.Embed,
            SaveExternalSubtitles: subtitles.Enabled && subtitles.KeepExternal,
            EmbedCover: cover.Enabled && cover.Embed,
            SaveExternalCover: cover.Enabled && cover.SaveExternal,
            IsClipEnabled: clip.Enabled,
            WarningsAndBlocks: nonInfo);
    }
}
