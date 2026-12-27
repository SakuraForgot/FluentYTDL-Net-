import type {
  AudioStreamFact,
  CanonicalMedia,
  ContainerKind,
  EffectiveIntent,
  ExecutionPlan,
  GlobalDefaultsConfig,
  IntentLayer,
  PlanDiagnostic,
  SubtitleTrackFact,
  VideoStreamFact,
} from '../../contracts/generated'

/**
 * Simplified PlanResolver for the browser mock. It follows the same cascade (defaults → preset
 * → batch → item) and the same container/audio-quality rules closely enough for UI work; the
 * real planner in FluentYTDL.Core remains authoritative.
 */
export function cascade(defaults: GlobalDefaultsConfig, layers: readonly (IntentLayer | null | undefined)[]): EffectiveIntent {
  let e: EffectiveIntent = {
    deliveryMode: defaults.deliveryMode,
    video: defaults.video,
    audio: defaults.audio,
    subtitles: defaults.subtitles,
    cover: defaults.cover,
    clipSection: { state: 'disabled' },
    preferredContainer: defaults.preferredContainer,
    audioExtractPreset: defaults.audioExtractPreset,
    outputDirectory: defaults.outputDirectory,
    filenameTemplate: defaults.filenameTemplate,
    rateLimitKiBps: defaults.rateLimitKiBps,
    minAcceptableNominalTier: defaults.minAcceptableNominalTier,
    embedMetadata: defaults.embedMetadata,
    embedChapters: defaults.embedChapters,
    loudnessNormalize: defaults.loudnessNormalize,
    forceGuestMode: null,
    accountProfileId: null,
    route: null,
    ytDlpCore: null,
    acceptRestrictedQuality: false,
  }
  for (const l of layers) {
    if (!l) continue
    e = {
      deliveryMode: l.deliveryMode.state === 'explicit' ? l.deliveryMode.mode : e.deliveryMode,
      video: l.video.state === 'inherit' ? e.video : l.video,
      audio: l.audio.state === 'inherit' ? e.audio : l.audio,
      subtitles: l.subtitles.state === 'inherit' ? e.subtitles : l.subtitles,
      cover: l.cover.state === 'inherit' ? e.cover : l.cover,
      clipSection: l.clipSection.state === 'inherit' ? e.clipSection : l.clipSection,
      preferredContainer: l.preferredContainer.state === 'explicit' ? l.preferredContainer.value : e.preferredContainer,
      audioExtractPreset: l.audioExtract.state === 'explicit' ? l.audioExtract.preset : e.audioExtractPreset,
      outputDirectory: l.outputDirectory.state === 'explicit' ? l.outputDirectory.value : e.outputDirectory,
      filenameTemplate: l.filenameTemplate.state === 'explicit' ? l.filenameTemplate.value : e.filenameTemplate,
      rateLimitKiBps: l.rateLimitKiBps.state === 'explicit' ? l.rateLimitKiBps.value : l.rateLimitKiBps.state === 'disabled' ? null : e.rateLimitKiBps,
      minAcceptableNominalTier: l.minAcceptableNominalTier.state === 'explicit' ? l.minAcceptableNominalTier.value : l.minAcceptableNominalTier.state === 'disabled' ? null : e.minAcceptableNominalTier,
      embedMetadata: l.embedMetadata.state === 'explicit' ? l.embedMetadata.value : e.embedMetadata,
      embedChapters: l.embedChapters.state === 'explicit' ? l.embedChapters.value : e.embedChapters,
      loudnessNormalize: l.loudnessNormalize.state === 'explicit' ? l.loudnessNormalize.value : e.loudnessNormalize,
      forceGuestMode: e.forceGuestMode,
      accountProfileId: e.accountProfileId,
      route: e.route,
      ytDlpCore: e.ytDlpCore,
      acceptRestrictedQuality: e.acceptRestrictedQuality,
    }
  }
  return e
}

const CODEC_RANK: Record<string, number> = { vp9: 3, av1: 2, avc1: 1, hevc: 0, unknown: -1 }

function pickVideo(media: CanonicalMedia, intent: EffectiveIntent): VideoStreamFact | undefined {
  const v = intent.video
  if (v.state === 'explicit') return media.videoStreams.find((s) => s.formatId === v.formatId)
  const cap = v.state === 'auto' && v.maxNominalTier ? v.maxNominalTier : 99999
  const preferHdr = v.state === 'auto' && v.preferHdr
  const pool = media.videoStreams.filter((s) => s.nominalTier <= cap)
  const list = pool.length ? pool : [...media.videoStreams].sort((a, b) => a.nominalTier - b.nominalTier).slice(0, 1)
  return [...list].sort((a, b) =>
    b.nominalTier - a.nominalTier
    || (b.fps ?? 0) - (a.fps ?? 0)
    || (preferHdr ? Number(b.dynamicRange !== 'sdr') - Number(a.dynamicRange !== 'sdr') : Number(a.dynamicRange !== 'sdr') - Number(b.dynamicRange !== 'sdr'))
    || (CODEC_RANK[b.codecFamily] ?? 0) - (CODEC_RANK[a.codecFamily] ?? 0),
  )[0]
}

function pickAudio(media: CanonicalMedia, intent: EffectiveIntent): AudioStreamFact[] {
  const a = intent.audio
  if (a.state === 'disabled') return []
  if (a.state === 'explicit') return a.formatIds.map((id) => media.audioStreams.find((s) => s.formatId === id)).filter((x): x is AudioStreamFact => !!x)
  if (a.state !== 'auto') return media.audioStreams.slice(0, 1)
  const lang0 = a.preferredLangs[0]?.split('-')[0]
  const original = media.audioStreams.filter((s) => s.role === 'original')
  let pool: readonly AudioStreamFact[] = a.strategy === 'language_first' && lang0
    ? media.audioStreams.filter((s) => (s.languageCode ?? '').split('-')[0] === lang0)
    : original
  if (!pool.length) pool = original.length ? original : media.audioStreams
  if (!pool.length) return []
  const sorted = [...pool].sort((x, y) => (y.audioBitrateKbps ?? 0) - (x.audioBitrateKbps ?? 0))
  const q = a.quality ?? 'best'
  if (q === 'compact') return [sorted[sorted.length - 1]]
  if (q === 'standard') return [sorted.find((s) => (s.audioBitrateKbps ?? 0) <= 128) ?? sorted[sorted.length - 1]]
  return [sorted[0]]
}

function pickSubs(media: CanonicalMedia, intent: EffectiveIntent): SubtitleTrackFact[] {
  const s = intent.subtitles
  if (s.state === 'explicit') return s.trackIds.map((id) => media.subtitleTracks.find((t) => t.trackId === id)).filter((x): x is SubtitleTrackFact => !!x)
  if (s.state !== 'auto') return []
  const out: SubtitleTrackFact[] = []
  for (const lang of s.preferredLangs) {
    const base = lang.split('-')[0]
    const manual = media.subtitleTracks.find((t) => t.sourceKind === 'manual' && (t.targetLanguage === lang || t.targetLanguage.split('-')[0] === base))
    const asr = s.sourcePolicy !== 'manual_only' ? media.subtitleTracks.find((t) => t.sourceKind === 'asr' && t.targetLanguage.split('-')[0] === base) : undefined
    const hit = manual ?? asr
    if (hit && !out.includes(hit)) out.push(hit)
  }
  return out
}

function losslessContainer(v: VideoStreamFact | undefined, auds: AudioStreamFact[]): ContainerKind {
  if (!v) return auds[0]?.codecFamily === 'aac' ? 'mp4' : 'webm'
  if (!auds.length) return v.codecFamily === 'avc1' ? 'mp4' : 'webm'
  if ((v.codecFamily === 'vp9' || v.codecFamily === 'av1') && auds.every((a) => a.codecFamily === 'opus')) return 'webm'
  if (v.codecFamily === 'avc1' && auds.every((a) => a.codecFamily === 'aac')) return 'mp4'
  return 'mkv'
}

function diag(code: string, severity: PlanDiagnostic['severity'], parameters: Record<string, string> = {}, suggestedActionCode: string | null = null): PlanDiagnostic {
  return { code, severity, parameters, suggestedActionCode }
}

export function resolvePlan(media: CanonicalMedia | null, intent: EffectiveIntent): ExecutionPlan {
  const blind = !media
  const mode = intent.deliveryMode
  const diagnostics: PlanDiagnostic[] = []
  const video = !blind && (mode === 'video_with_audio' || mode === 'video_only') ? pickVideo(media, intent) : undefined
  const auds = !blind && (mode === 'video_with_audio' || mode === 'audio_only') ? pickAudio(media, intent) : []
  const subs = !blind ? pickSubs(media, intent) : []
  const subsOn = intent.subtitles.state === 'auto' || intent.subtitles.state === 'explicit'
  const embedSubs = subsOn && (intent.subtitles.state === 'auto' || intent.subtitles.state === 'explicit') && intent.subtitles.embed
  const clipOn = intent.clipSection.state === 'explicit'

  let ext: string = 'mkv'
  let overridden = false
  let reasonCode: string | null = null
  const requested = intent.preferredContainer
  if (mode === 'audio_only') {
    const map: Record<string, string> = { best_original: auds[0]?.codecFamily === 'aac' ? 'm4a' : 'opus', mp3_320: 'mp3', mp3_192: 'mp3', mp3_v0: 'mp3', aac_256: 'm4a', opus_128: 'opus', flac: 'flac', wav: 'wav' }
    ext = map[intent.audioExtractPreset] ?? 'mp3'
  } else if (mode === 'subtitle_only') {
    ext = intent.subtitles.state === 'auto' || intent.subtitles.state === 'explicit' ? (intent.subtitles.outputFormat === 'original' ? 'vtt' : intent.subtitles.outputFormat) : 'srt'
  } else if (mode === 'cover_only') {
    const cov = intent.cover
    const cFmt = cov.state === 'auto' || cov.state === 'explicit' ? cov.outputFormat : 'jpg'
    const pickedThumb = cov.state === 'explicit'
      ? media?.thumbnails.find((t) => t.candidateId === cov.candidateId)
      : media?.thumbnails[0]
    ext = cFmt === 'original' ? (pickedThumb?.ext ?? 'jpg') : cFmt
  } else {
    const lossless = losslessContainer(video, auds)
    ext = requested === 'auto' ? lossless : requested
    if (auds.length > 1 && ext !== 'mkv') {
      diagnostics.push(diag('container_upgraded_audio_multistream', 'info', { from: ext, to: 'mkv' }))
      ext = 'mkv'; overridden = true; reasonCode = 'audio_multistream'
    } else if (embedSubs && subs.length > 1 && ext !== 'mkv' && !clipOn) {
      diagnostics.push(diag('container_upgraded_subtitle_multi_lang', 'info', { from: ext, to: 'mkv' }, 'subtitles_external'))
      ext = 'mkv'; overridden = true; reasonCode = 'subtitle_multi_lang'
    } else if (requested === 'auto' && lossless === 'mkv' && video && auds[0]) {
      diagnostics.push(diag('container_upgraded_audio_multistream', 'info', { from: 'mp4', to: 'mkv' }))
    }
    if (video && (video.dynamicRange !== 'sdr' || video.codecFamily === 'vp9' || video.codecFamily === 'av1') && ext === 'mp4') {
      diagnostics.push(diag('codec_mp4_vp9_av1_compat', 'warning', { codec: video.codecFamily, container: 'MP4' }, 'container_auto'))
    }
    if (ext === 'mp4' && auds.some((a) => a.codecFamily === 'opus')) {
      diagnostics.push(diag('codec_mp4_opus_compat', 'warning', { container: 'MP4' }, 'container_auto'))
    }
    if (ext === 'webm' && (video?.codecFamily === 'avc1' || video?.codecFamily === 'hevc')) {
      diagnostics.push(diag('codec_webm_h26x_incompatible', 'warning', { codec: video.codecFamily, container: 'WebM' }, 'container_auto'))
    }
    if (ext === 'webm' && auds.some((a) => a.codecFamily === 'aac')) {
      diagnostics.push(diag('codec_webm_aac_incompatible', 'warning', { container: 'WebM' }, 'container_auto'))
    }
  }
  if (clipOn && subsOn && mode !== 'subtitle_only') diagnostics.push(diag('clip_disables_subtitles', 'warning', {}, 'clip_off'))
  if (subsOn && mode === 'subtitle_only' && subs.length === 0 && !blind) diagnostics.push(diag('subtitle_delivery_target_unset', 'blocked'))
  if (subsOn && mode !== 'subtitle_only' && subs.length === 0 && !blind && intent.subtitles.state === 'auto' && intent.subtitles.preferredLangs.length === 0) {
    diagnostics.push(diag('subtitle_delivery_target_unset', 'warning', {}, 'subtitles_off'))
  }
  if (media?.sabrRestrictedSuspected) diagnostics.push(diag('quality_restricted_hint', 'restricted', { maxTier: '720' }, 'login_youtube'))

  const blocked = diagnostics.find((d) => d.severity === 'blocked')
  const cov = intent.cover
  const coverOn = cov.state === 'auto' || cov.state === 'explicit'
  const coverFmt = cov.state === 'auto' || cov.state === 'explicit' ? cov.outputFormat : 'jpg'
  const pickedCover = cov.state === 'explicit'
    ? media?.thumbnails.find((t) => t.candidateId === cov.candidateId) ?? media?.thumbnails[0]
    : media?.thumbnails.find((t) => t.probeState !== 'not_found' && t.probeState !== 'placeholder_too_small') ?? media?.thumbnails[0]
  const coverEmbed = cov.state === 'auto' || cov.state === 'explicit' ? cov.embed : false
  const coverExt = cov.state === 'auto' || cov.state === 'explicit' ? cov.saveExternal : false
  const tierCap = intent.video.state === 'auto' ? intent.video.maxNominalTier : null

  return {
    isExecutable: !blocked,
    requiresFactsBeforeExecution: blind,
    blockedReasonCode: blocked?.code ?? null,
    factsState: blind ? 'deferred_blind_preset' : 'resolved_from_canonical',
    deliveryMode: mode,
    container: { requestedContainer: requested, resolvedContainer: ext, resolvedAudioFormat: mode === 'audio_only' ? ext : null, resolvedExtension: ext, overridden, reasonCode, needsAudioMultistreams: auds.length > 1 },
    video: { enabled: !!video || (blind && (mode === 'video_with_audio' || mode === 'video_only')), selectedFormatId: video?.formatId ?? null, targetNominalTier: tierCap, selectedNominalTier: video?.nominalTier ?? null, selectedCodecLabel: video?.codecFamily ?? null, dynamicRange: video?.dynamicRange ?? null },
    audio: { enabled: auds.length > 0, selectedFormatIds: auds.map((x) => x.formatId), strategy: intent.audio.state === 'auto' ? intent.audio.strategy : 'original_first', useMultistreams: auds.length > 1, audioRankingPreview: [] },
    subtitles: { enabled: subsOn, resolutionMode: !subsOn ? 'disabled' : subs.length ? 'exact_tracks' : 'no_match', selectedTrackIds: subs.map((s) => s.trackId), subLangsArgs: subs.map((s) => s.extractorLangKey), missedLanguagePrefs: [], outputFormat: intent.subtitles.state === 'auto' || intent.subtitles.state === 'explicit' ? intent.subtitles.outputFormat : 'srt', embed: !!embedSubs, keepExternal: intent.subtitles.state === 'auto' || intent.subtitles.state === 'explicit' ? intent.subtitles.keepExternal : false },
    cover: { enabled: coverOn, selectedCandidateId: pickedCover?.candidateId ?? null, candidateUrl: pickedCover?.url ?? null, outputFormat: coverFmt, embed: !!coverEmbed, saveExternal: !!coverExt, fetchSelectedCandidateDirectly: mode === 'cover_only' && !!pickedCover },
    clip: { enabled: clipOn, startSeconds: intent.clipSection.state === 'explicit' ? intent.clipSection.startSeconds : null, endSeconds: intent.clipSection.state === 'explicit' ? intent.clipSection.endSeconds : null, mode: intent.clipSection.state === 'explicit' ? intent.clipSection.mode : null, downloadSectionsArg: null, forceKeyframesAtCuts: intent.clipSection.state === 'explicit' && intent.clipSection.mode === 'precise', requiresGlobalPreciseSlot: false },
    qualityCheck: { targetNominalTier: tierCap, maxAvailableNominalTier: media?.maxNominalVideoTier ?? null, minAcceptableFloorTier: intent.minAcceptableNominalTier, passedFloor: true, restriction: media?.sabrRestrictedSuspected ? 'sabr_forced' : null },
    cliSpec: {
      skipDownload: mode === 'subtitle_only' || mode === 'cover_only',
      formatExpression: blind ? (tierCap ? `bv*[height<=${tierCap}]+ba/b` : 'bv*+ba/b') : [video?.formatId, ...auds.map((x) => x.formatId)].filter(Boolean).join('+') || null,
      formatSortArgs: blind && intent.audio.state === 'auto' && intent.audio.quality !== 'best' ? [intent.audio.quality === 'compact' ? '+abr' : 'abr~128'] : [],
      mergeOutputFormat: mode === 'video_with_audio' ? ext : null,
      audioMultistreams: auds.length > 1,
      extractAudio: mode === 'audio_only',
      audioFormat: mode === 'audio_only' && intent.audioExtractPreset !== 'best_original' ? ext : null,
      audioQuality: null,
      writeSub: subsOn,
      writeAutoSub: intent.subtitles.state === 'auto' && intent.subtitles.sourcePolicy !== 'manual_only',
      subLangs: subs.map((s) => s.extractorLangKey),
      embedSubs: !!embedSubs && !clipOn,
      convertSubs: (intent.subtitles.state === 'auto' || intent.subtitles.state === 'explicit') && intent.subtitles.outputFormat !== 'original' ? intent.subtitles.outputFormat : null,
      writeThumbnail: coverOn,
      convertThumbnails: coverOn ? 'jpg' : null,
      embedChapters: intent.embedChapters && !clipOn,
      noEmbedMetadata: !intent.embedMetadata,
      noEmbedInfoJson: true,
      downloadSections: intent.clipSection.state === 'explicit' ? `*${intent.clipSection.startSeconds}-${intent.clipSection.endSeconds}` : null,
      forceKeyframesAtCuts: intent.clipSection.state === 'explicit' && intent.clipSection.mode === 'precise',
      rateLimitArg: intent.rateLimitKiBps ? `${intent.rateLimitKiBps}K` : null,
    },
    postProcessSteps: [
      ...(video && auds.length > 0 && !video.hasBundledAudio
        ? [{ stepKey: 'merge_mux', owner: 'yt_dlp_native' as const, targetScope: ext ?? '' }]
        : []),
      ...(video || auds.length > 0
        ? [{ stepKey: 'embed_cover_and_metadata', owner: 'app_ffmpeg_metadata' as const, targetScope: ext ?? '' }]
        : []),
    ],
    diagnostics,
    receipt: {
      isExecutable: !blocked, requiresFactsBeforeExecution: blind, factsState: blind ? 'deferred_blind_preset' : 'resolved_from_canonical', deliveryMode: mode,
      primaryVideoLabel: video ? `${video.nominalTier}p` : null, primaryAudioLabel: auds[0] ? `${auds[0].audioBitrateKbps}k` : null, resolvedExtension: ext,
      subtitleCount: subs.length, embedSubtitles: !!embedSubs, saveExternalSubtitles: false, embedCover: !!coverEmbed, saveExternalCover: !!coverExt, isClipEnabled: clipOn,
      warningsAndBlocks: diagnostics.filter((d) => d.severity !== 'info'),
    },
  }
}
