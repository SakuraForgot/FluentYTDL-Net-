import type {
  AudioExtractPreset,
  AudioQualityPreference,
  AudioSelectionOverride,
  ContainerKind,
  CoverOutputFormat,
  CoverSelectionOverride,
  DeliveryMode,
  EffectiveIntent,
  GlobalDefaultsConfig,
  IntentLayer,
  SubtitleOutputFormat,
  SubtitleSelectionOverride,
  SubtitleSourcePolicy,
  VideoCodecFamily,
  VideoSelectionOverride,
} from '../contracts/generated'

/**
 * User-level download configuration shared by every configuration surface (home “下载设置”
 * panel, playlist “整个列表” bar, settings › 下载 defaults, single-video result and the playlist
 * item drawer — spec D51 “同一配置组件复用”). It is translated to/from the backend IntentLayer
 * so the planner remains the single source of truth.
 */
export type Deliver = 'video' | 'vonly' | 'audio' | 'subs' | 'cover'
export type TierChoice = 'best' | 2160 | 1440 | 1080 | 720 | 480
export type SubMode = 'embed' | 'file' | 'both'
export type CoverMode = 'embed' | 'file' | 'both' | 'none'
export type ConfigMode = 'standard' | 'pro'

export interface ClipConfig {
  on: boolean
  start: number
  end: number
  precise: boolean
}

export interface MediaConfig {
  deliver: Deliver
  mode: ConfigMode
  tier: TierChoice
  aq: AudioQualityPreference
  /** 'orig' = original language first; otherwise a language code preferred first. */
  alang: string
  /** Pro mode explicit picks (null = automatic). */
  videoFormatId: string | null
  audioFormatIds: string[] | null
  subsOn: boolean
  subLangs: string[]
  /** Explicit subtitle tracks chosen on a resolved video (null = pick by language). */
  subTrackIds: string[] | null
  subMode: SubMode
  subAsr: boolean
  subFmt: SubtitleOutputFormat
  cover: CoverMode
  coverFmt: CoverOutputFormat
  coverCandidateId: string | null
  meta: boolean
  chapters: boolean
  clip: ClipConfig
  container: ContainerKind
  audioFmt: AudioExtractPreset
  loudnorm: boolean
  /** L2 global preferences carried through (settings › 下载). */
  preferHdr: boolean
  preferredCodec: VideoCodecFamily | null
  preferredAudioLangs: string[]
  outputDir: string | null
}

export const DELIVER_VALUES: readonly Deliver[] = ['video', 'vonly', 'audio', 'subs', 'cover']
export const TIER_VALUES: readonly TierChoice[] = ['best', 2160, 1440, 1080, 720, 480]
export const AQ_VALUES: readonly AudioQualityPreference[] = ['best', 'standard', 'compact']
export const SUB_FORMATS: readonly SubtitleOutputFormat[] = ['srt', 'vtt', 'ass', 'lrc', 'original']
export const COVER_FORMATS: readonly CoverOutputFormat[] = ['jpg', 'png', 'webp', 'original']
export const VIDEO_CONTAINERS: readonly ContainerKind[] = ['auto', 'mp4', 'mkv', 'webm', 'mov']
export const AUDIO_PRESETS: readonly AudioExtractPreset[] = ['best_original', 'mp3_320', 'mp3_192', 'mp3_v0', 'aac_256', 'opus_128', 'flac', 'wav']

/** Nominal bitrate of each audio quality preference (kbps), used for blind estimates. */
export const AQ_KBPS: Record<AudioQualityPreference, number> = { best: 160, standard: 128, compact: 64 }

export const isVideoDeliver = (d: Deliver): boolean => d === 'video' || d === 'vonly'

export function deliverToMode(d: Deliver): DeliveryMode {
  switch (d) {
    case 'vonly': return 'video_only'
    case 'audio': return 'audio_only'
    case 'subs': return 'subtitle_only'
    case 'cover': return 'cover_only'
    default: return 'video_with_audio'
  }
}

export function modeToDeliver(m: DeliveryMode): Deliver {
  switch (m) {
    case 'video_only': return 'vonly'
    case 'audio_only': return 'audio'
    case 'subtitle_only': return 'subs'
    case 'cover_only': return 'cover'
    default: return 'video'
  }
}

export function createDefaultConfig(): MediaConfig {
  return {
    deliver: 'video',
    mode: 'standard',
    tier: 'best',
    aq: 'best',
    alang: 'orig',
    videoFormatId: null,
    audioFormatIds: null,
    subsOn: false,
    subLangs: ['zh-Hans', 'en'],
    subTrackIds: null,
    subMode: 'embed',
    subAsr: true,
    subFmt: 'srt',
    cover: 'embed',
    coverFmt: 'jpg',
    coverCandidateId: null,
    meta: true,
    chapters: true,
    clip: { on: false, start: 0, end: 0, precise: false },
    container: 'auto',
    audioFmt: 'best_original',
    loudnorm: false,
    preferHdr: false,
    preferredCodec: null,
    preferredAudioLangs: ['zh-Hans', 'en'],
    outputDir: null,
  }
}

export function cloneConfig(c: MediaConfig): MediaConfig {
  return {
    ...c,
    subLangs: [...c.subLangs],
    subTrackIds: c.subTrackIds ? [...c.subTrackIds] : null,
    audioFormatIds: c.audioFormatIds ? [...c.audioFormatIds] : null,
    preferredAudioLangs: [...c.preferredAudioLangs],
    clip: { ...c.clip },
  }
}

export function configsEqual(a: MediaConfig, b: MediaConfig): boolean {
  return JSON.stringify(a) === JSON.stringify(b)
}

/** Strips per-video choices so a config can serve as a list/preset baseline. */
export function toBaseline(c: MediaConfig): MediaConfig {
  const out = cloneConfig(c)
  out.mode = 'standard'
  out.videoFormatId = null
  out.audioFormatIds = null
  out.subTrackIds = null
  out.coverCandidateId = null
  out.clip = { on: false, start: 0, end: 0, precise: false }
  return out
}

function tierFromMax(max: number | null | undefined): TierChoice {
  if (max === null || max === undefined) return 'best'
  const found = TIER_VALUES.find((v) => v !== 'best' && v === max)
  return found ?? 'best'
}

function readVideo(c: MediaConfig, v: VideoSelectionOverride): void {
  if (v.state === 'auto') {
    c.tier = tierFromMax(v.maxNominalTier)
    c.preferHdr = v.preferHdr
    c.preferredCodec = v.preferredCodec
  } else if (v.state === 'explicit') {
    c.videoFormatId = v.formatId
    c.mode = 'pro'
  }
}

function readAudio(c: MediaConfig, a: AudioSelectionOverride): void {
  if (a.state === 'auto') {
    c.preferredAudioLangs = [...a.preferredLangs]
    c.alang = a.strategy === 'language_first' && a.preferredLangs.length > 0 ? a.preferredLangs[0] : 'orig'
    c.aq = a.quality ?? 'best'
  } else if (a.state === 'explicit') {
    c.audioFormatIds = [...a.formatIds]
    c.mode = 'pro'
  }
}

function readSubtitles(c: MediaConfig, s: SubtitleSelectionOverride): void {
  if (s.state === 'disabled' || s.state === 'inherit') {
    c.subsOn = false
    return
  }
  c.subsOn = true
  c.subFmt = s.outputFormat
  c.subMode = s.embed && s.keepExternal ? 'both' : s.embed ? 'embed' : 'file'
  if (s.state === 'auto') {
    c.subLangs = [...s.preferredLangs]
    c.subAsr = s.sourcePolicy !== 'manual_only'
  } else {
    c.subTrackIds = [...s.trackIds]
  }
}

function readCover(c: MediaConfig, s: CoverSelectionOverride): void {
  if (s.state === 'disabled') {
    c.cover = 'none'
    c.coverCandidateId = null
  } else if (s.state === 'auto' || s.state === 'explicit') {
    c.cover = s.embed && s.saveExternal ? 'both' : s.embed ? 'embed' : s.saveExternal ? 'file' : 'none'
    c.coverFmt = s.outputFormat ?? 'jpg'
    c.coverCandidateId = s.state === 'explicit' ? s.candidateId : null
  }
}

/** Builds the UI config from the persisted global defaults (settings.defaultPreset). */
export function configFromDefaults(d: GlobalDefaultsConfig): MediaConfig {
  const c = createDefaultConfig()
  c.deliver = modeToDeliver(d.deliveryMode)
  readVideo(c, d.video)
  readAudio(c, d.audio)
  c.subLangs = [...d.subtitleDefaults.preferredLangs]
  c.subAsr = d.subtitleDefaults.sourcePolicy !== 'manual_only'
  c.subFmt = d.subtitleDefaults.outputFormat
  c.subMode = d.subtitleDefaults.embed && d.subtitleDefaults.keepExternal ? 'both' : d.subtitleDefaults.embed ? 'embed' : 'file'
  readSubtitles(c, d.subtitles)
  readCover(c, d.cover)
  c.container = d.preferredContainer
  c.audioFmt = d.audioExtractPreset
  c.meta = d.embedMetadata
  c.chapters = d.embedChapters
  c.loudnorm = d.loudnessNormalize
  c.outputDir = d.outputDirectory
  return toBaseline(c)
}

/** Prefills a config from a task's effective intent (task “重新解析”, spec §8.3). */
export function configFromIntent(i: EffectiveIntent): MediaConfig {
  const c = createDefaultConfig()
  c.deliver = modeToDeliver(i.deliveryMode)
  readVideo(c, i.video)
  readAudio(c, i.audio)
  readSubtitles(c, i.subtitles)
  readCover(c, i.cover)
  if (i.clipSection.state === 'explicit') {
    c.clip = { on: true, start: i.clipSection.startSeconds, end: i.clipSection.endSeconds, precise: i.clipSection.mode === 'precise' }
  }
  c.container = i.preferredContainer
  c.audioFmt = i.audioExtractPreset
  c.meta = i.embedMetadata
  c.chapters = i.embedChapters
  c.loudnorm = i.loudnessNormalize
  c.outputDir = i.outputDirectory
  // Explicit stream ids from the old run may not exist after re-extraction: start in standard
  // mode with the same caps, the user can re-pick streams in pro mode.
  c.videoFormatId = null
  c.audioFormatIds = null
  c.mode = 'standard'
  return c
}

function subtitleOverride(c: MediaConfig): SubtitleSelectionOverride {
  const subsOnly = c.deliver === 'subs'
  if (!subsOnly && !c.subsOn) return { state: 'disabled' }
  const embed = subsOnly ? false : c.subMode !== 'file'
  const keepExternal = subsOnly ? true : c.subMode !== 'embed'
  if (c.subTrackIds && c.subTrackIds.length > 0) {
    return { state: 'explicit', trackIds: [...c.subTrackIds], outputFormat: c.subFmt, embed, keepExternal }
  }
  const sourcePolicy: SubtitleSourcePolicy = c.subAsr ? 'manual_and_asr' : 'manual_only'
  return { state: 'auto', preferredLangs: [...c.subLangs], sourcePolicy, maxLanguages: null, outputFormat: c.subFmt, embed, keepExternal }
}

function coverOverride(c: MediaConfig): CoverSelectionOverride {
  if (c.deliver === 'cover') {
    if (c.coverCandidateId) {
      return {
        state: 'explicit',
        candidateId: c.coverCandidateId,
        outputFormat: c.coverFmt,
        embed: false,
        saveExternal: true,
      }
    }
    return { state: 'auto', outputFormat: c.coverFmt, embed: false, saveExternal: true }
  }
  if (c.cover === 'none') return { state: 'disabled' }
  return { state: 'auto', outputFormat: 'jpg', embed: c.cover === 'embed' || c.cover === 'both', saveExternal: c.cover === 'file' || c.cover === 'both' }
}

function audioOverride(c: MediaConfig): AudioSelectionOverride {
  if (c.audioFormatIds && c.audioFormatIds.length > 0) {
    return { state: 'explicit', formatIds: [...c.audioFormatIds], enableMultistreams: c.audioFormatIds.length > 1 }
  }
  const orig = c.alang === 'orig'
  const langs = orig ? [...c.preferredAudioLangs] : [c.alang, ...c.preferredAudioLangs.filter((l) => l !== c.alang)]
  return {
    state: 'auto',
    strategy: orig ? 'original_first' : 'language_first',
    preferredLangs: langs,
    allowDescriptive: false,
    enableMultistreams: false,
    quality: c.aq,
  }
}

function videoOverride(c: MediaConfig): VideoSelectionOverride {
  if (c.videoFormatId) return { state: 'explicit', formatId: c.videoFormatId }
  return { state: 'auto', maxNominalTier: c.tier === 'best' ? null : c.tier, preferredCodec: c.preferredCodec, preferHdr: c.preferHdr }
}

/** Translates a UI config into a fully explicit IntentLayer for the planner. */
export function configToLayer(c: MediaConfig): IntentLayer {
  return {
    deliveryMode: { state: 'explicit', mode: deliverToMode(c.deliver) },
    video: videoOverride(c),
    audio: audioOverride(c),
    subtitles: subtitleOverride(c),
    cover: coverOverride(c),
    clipSection: c.clip.on && c.clip.end > c.clip.start
      ? { state: 'explicit', startSeconds: c.clip.start, endSeconds: c.clip.end, mode: c.clip.precise ? 'precise' : 'coarse' }
      : { state: 'disabled' },
    preferredContainer: { state: 'explicit', value: c.container },
    audioExtract: { state: 'explicit', preset: c.audioFmt },
    outputDirectory: c.outputDir ? { state: 'explicit', value: c.outputDir } : { state: 'inherit' },
    filenameTemplate: { state: 'inherit' },
    rateLimitKiBps: { state: 'inherit' },
    minAcceptableNominalTier: { state: 'inherit' },
    embedMetadata: { state: 'explicit', value: c.meta },
    embedChapters: { state: 'explicit', value: c.chapters },
    loudnessNormalize: { state: 'explicit', value: c.loudnorm },
  }
}

/** Writes a baseline config back into the persisted defaults (“保存为默认”). */
export function applyConfigToDefaults(base: GlobalDefaultsConfig, c: MediaConfig): GlobalDefaultsConfig {
  const subsAuto = subtitleOverride({ ...c, subsOn: true, subTrackIds: null, deliver: c.deliver === 'subs' ? 'video' : c.deliver })
  const prefs = subsAuto.state === 'auto'
    ? { preferredLangs: subsAuto.preferredLangs, sourcePolicy: subsAuto.sourcePolicy, maxLanguages: base.subtitleDefaults.maxLanguages, outputFormat: subsAuto.outputFormat, embed: subsAuto.embed, keepExternal: subsAuto.keepExternal }
    : base.subtitleDefaults
  const baseline = toBaseline(c)
  return {
    ...base,
    deliveryMode: deliverToMode(baseline.deliver),
    video: videoOverride(baseline),
    audio: audioOverride(baseline),
    subtitles: baseline.subsOn ? subtitleOverride({ ...baseline, deliver: 'video' }) : { state: 'disabled' },
    subtitleDefaults: prefs,
    cover: baseline.deliver === 'cover'
      ? {
          state: 'auto',
          outputFormat: baseline.coverFmt,
          embed: base.cover.state === 'auto' || base.cover.state === 'explicit' ? base.cover.embed : false,
          saveExternal: base.cover.state === 'auto' || base.cover.state === 'explicit' ? base.cover.saveExternal : false,
        }
      : coverOverride(baseline),
    preferredContainer: baseline.container,
    audioExtractPreset: baseline.audioFmt,
    outputDirectory: baseline.outputDir ?? base.outputDirectory,
    embedMetadata: baseline.meta,
    embedChapters: baseline.chapters,
    loudnessNormalize: baseline.loudnorm,
  }
}

/** For a playlist item: a list cap at/above what this video offers simply means “best” here. */
export function fitConfigToMedia(c: MediaConfig, maxTier: number | null): MediaConfig {
  const out = cloneConfig(c)
  if (maxTier && out.tier !== 'best' && out.tier >= maxTier) out.tier = 'best'
  return out
}
