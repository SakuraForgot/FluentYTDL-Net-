import type {
  AudioCodecFamily,
  AudioStreamFact,
  AudioTrackRole,
  CanonicalMedia,
  DynamicRangeKind,
  ExecutionPlan,
  SubtitleTrackFact,
  ThumbnailCandidate,
  VideoCodecFamily,
  VideoStreamFact,
} from '../contracts/generated'
import { AQ_KBPS, type MediaConfig, isVideoDeliver } from './mediaConfig'

function healthRank(s: { isDamagedOrBroken: boolean; isMissingPot: boolean; hasMaybeDrm: boolean }): number {
  if (s.isDamagedOrBroken) return 0
  if (s.isMissingPot) return 1
  if (s.hasMaybeDrm) return 2
  return 3
}

function drRank(dr: DynamicRangeKind): number {
  switch (dr) {
    case 'dolby_vision': return 4
    case 'hdr10_plus': return 3
    case 'hdr10': return 2
    case 'hlg': return 1
    default: return 0
  }
}

function vCodecRank(c: VideoCodecFamily): number {
  switch (c) {
    case 'av1': return 4
    case 'hevc': return 3
    case 'vp9': return 2
    case 'avc1': return 1
    default: return 0
  }
}

function aCodecRank(c: AudioCodecFamily): number {
  switch (c) {
    case 'flac': return 6
    case 'eac3': return 5
    case 'ac3': return 4
    case 'opus': return 3
    case 'aac': return 2
    case 'vorbis':
    case 'mp3': return 1
    default: return 0
  }
}

function aRoleRank(r: AudioTrackRole): number {
  switch (r) {
    case 'original': return 3
    case 'default': return 2
    case 'dub': return 1
    default: return 0
  }
}

/** Sort video streams descending by health, resolution, HDR, FPS, codec, bitrate, and size. */
export function sortVideoStreamsDesc(streams: readonly VideoStreamFact[]): VideoStreamFact[] {
  return [...streams].sort((a, b) =>
    healthRank(b) - healthRank(a)
    || b.nominalTier - a.nominalTier
    || Math.max(b.width, b.height) - Math.max(a.width, a.height)
    || drRank(b.dynamicRange) - drRank(a.dynamicRange)
    || Math.round(b.fps ?? 0) - Math.round(a.fps ?? 0)
    || vCodecRank(b.codecFamily) - vCodecRank(a.codecFamily)
    || (b.videoBitrateKbps ?? b.totalBitrateKbps ?? 0) - (a.videoBitrateKbps ?? a.totalBitrateKbps ?? 0)
    || (b.sizeBytes ?? 0) - (a.sizeBytes ?? 0)
    || a.formatId.localeCompare(b.formatId))
}

/** Sort audio streams descending by health, bitrate, role, codec, and size. */
export function sortAudioStreamsDesc(streams: readonly AudioStreamFact[]): AudioStreamFact[] {
  return [...streams].sort((a, b) =>
    healthRank(b) - healthRank(a)
    || Math.round(b.audioBitrateKbps ?? 0) - Math.round(a.audioBitrateKbps ?? 0)
    || aRoleRank(b.role) - aRoleRank(a.role)
    || aCodecRank(b.codecFamily) - aCodecRank(a.codecFamily)
    || (b.sizeBytes ?? 0) - (a.sizeBytes ?? 0)
    || a.formatId.localeCompare(b.formatId))
}

/** Video-only streams sorted highest quality first. */
export function pureVideoStreams(media: CanonicalMedia | null | undefined): VideoStreamFact[] {
  if (!media) return []
  return sortVideoStreamsDesc(media.videoStreams.filter((v) => !v.hasBundledAudio))
}

/** Muxed (video+audio bundled) streams sorted highest quality first. */
export function muxedVideoStreams(media: CanonicalMedia | null | undefined): VideoStreamFact[] {
  if (!media) return []
  return sortVideoStreamsDesc(media.videoStreams.filter((v) => v.hasBundledAudio))
}

/** Audio streams sorted highest quality first. */
export function sortedAudioStreams(media: CanonicalMedia | null | undefined): AudioStreamFact[] {
  if (!media) return []
  return sortAudioStreamsDesc(media.audioStreams)
}

/** Rough per-tier video sizes for a 12:48 reference clip; used only for blind estimates. */
const REF_SECONDS = 768
const BLIND_TIER_BYTES: Record<number, number> = { 4320: 3.4e9, 2160: 1.71e9, 1440: 9.2e8, 1080: 4.1e8, 720: 2e8, 480: 8.6e7, 360: 5e7 }

const AUDIO_PRESET_KBPS: Record<string, number> = { mp3_320: 320, mp3_192: 192, mp3_v0: 245, aac_256: 256, opus_128: 128, flac: 900, wav: 1411 }

export function maxNominalTier(media: CanonicalMedia | null | undefined): number | null {
  if (!media) return null
  if (media.maxNominalVideoTier > 0) return media.maxNominalVideoTier
  const tiers = media.videoStreams.map((v) => v.nominalTier)
  return tiers.length ? Math.max(...tiers) : null
}

export function videoById(media: CanonicalMedia | null | undefined, id: string | null | undefined): VideoStreamFact | undefined {
  if (!media || !id) return undefined
  return media.videoStreams.find((v) => v.formatId === id)
}

export function audioById(media: CanonicalMedia | null | undefined, id: string | null | undefined): AudioStreamFact | undefined {
  if (!media || !id) return undefined
  return media.audioStreams.find((a) => a.formatId === id)
}

export function selectedVideo(media: CanonicalMedia | null | undefined, plan: ExecutionPlan | null | undefined): VideoStreamFact | undefined {
  if (!plan?.video.enabled) return undefined
  return videoById(media, plan.video.selectedFormatId)
}

export function selectedAudio(media: CanonicalMedia | null | undefined, plan: ExecutionPlan | null | undefined): AudioStreamFact[] {
  if (!plan?.audio.enabled || !media) return []
  return plan.audio.selectedFormatIds.map((id) => audioById(media, id)).filter((a): a is AudioStreamFact => !!a)
}

export function isUsableCoverCandidate(c: ThumbnailCandidate): boolean {
  return c.probeState !== 'not_found' && c.probeState !== 'placeholder_too_small'
}

export function selectedCoverCandidate(
  media: CanonicalMedia | null | undefined,
  plan: ExecutionPlan | null | undefined,
  cfg?: MediaConfig | null,
): ThumbnailCandidate | null {
  if (!media?.thumbnails.length) return null
  const preferredId = cfg?.coverCandidateId ?? plan?.cover.selectedCandidateId
  if (preferredId) {
    const exact = media.thumbnails.find((t) => t.candidateId === preferredId)
    if (exact) return exact
  }
  return media.thumbnails.find(isUsableCoverCandidate) ?? media.thumbnails[0]
}

export function coverResolutionTier(width?: number | null, height?: number | null): '4K' | '2K' | 'FHD' | 'HD' | null {
  const w = width ?? 0
  const h = height ?? 0
  if (w >= 3840 || h >= 2160) return '4K'
  if (w >= 2560 || h >= 1440) return '2K'
  if (w >= 1920 || h >= 1080) return 'FHD'
  if (w >= 1280 || h >= 720) return 'HD'
  return null
}

export function streamSize(s: { sizeBytes: number | null; videoBitrateKbps?: number | null; totalBitrateKbps?: number | null; audioBitrateKbps?: number | null }, durationSeconds: number | null): number {
  if (s.sizeBytes && s.sizeBytes > 0) return s.sizeBytes
  const kbps = s.totalBitrateKbps ?? s.videoBitrateKbps ?? s.audioBitrateKbps ?? 0
  return durationSeconds && kbps ? (kbps * 1000 * durationSeconds) / 8 : 0
}

function clipFraction(cfg: MediaConfig, duration: number | null): number {
  if (!cfg.clip.on || !duration || duration <= 0) return 1
  return Math.max(0.01, Math.min(1, (cfg.clip.end - cfg.clip.start) / duration))
}

/** Estimated output size from the resolved plan and the media facts. */
export function estimatePlanSize(media: CanonicalMedia | null | undefined, plan: ExecutionPlan | null | undefined, cfg: MediaConfig): number {
  if (!media || !plan) return 0
  const dur = media.summary.durationSeconds
  const frac = clipFraction(cfg, dur)
  switch (cfg.deliver) {
    case 'subs': return Math.max(1, plan.subtitles.selectedTrackIds.length) * 4.2e4
    case 'cover': {
      const thumb = selectedCoverCandidate(media, plan, cfg)
      if (thumb?.contentLengthBytes && thumb.contentLengthBytes > 0) {
        return thumb.contentLengthBytes
      }
      if (thumb?.width && thumb?.height) {
        const px = thumb.width * thumb.height
        if (px >= 1280 * 720) return 1.8e5
        if (px >= 640 * 480) return 6.5e4
        return 3.2e4
      }
      return 1.8e5
    }
    case 'audio': {
      const a = selectedAudio(media, plan)[0]
      const presetKbps = AUDIO_PRESET_KBPS[cfg.audioFmt]
      if (presetKbps && dur) return ((presetKbps * 1000) / 8) * dur * frac
      return (a ? streamSize(a, dur) : 0) * frac
    }
    default: {
      const v = selectedVideo(media, plan)
      const auds = cfg.deliver === 'video' ? selectedAudio(media, plan) : []
      return ((v ? streamSize(v, dur) : 0) + auds.reduce((s, a) => s + streamSize(a, dur), 0)) * frac
    }
  }
}

/** Blind estimate (no facts yet) for a playlist row. */
export function estimateBlind(cfg: MediaConfig, durationSeconds: number | null, knownMaxTier: number | null): number {
  const dur = durationSeconds ?? 300
  const k = dur / REF_SECONDS
  if (cfg.deliver === 'subs') return Math.max(1, cfg.subLangs.length) * 4e4
  if (cfg.deliver === 'cover') return 1.8e5
  if (cfg.deliver === 'audio') {
    const kbps = AUDIO_PRESET_KBPS[cfg.audioFmt] ?? AQ_KBPS[cfg.aq]
    return ((kbps * 1000) / 8) * dur
  }
  const cap = cfg.tier === 'best' ? (knownMaxTier ?? 1080) : Math.min(cfg.tier, knownMaxTier ?? cfg.tier)
  const v = (BLIND_TIER_BYTES[cap] ?? BLIND_TIER_BYTES[1080]) * k
  const a = cfg.deliver === 'video' ? ((AQ_KBPS[cfg.aq] * 1000) / 8) * dur : 0
  return v + a
}

export interface TierFact {
  tier: number
  fps: number | null
  hdr: boolean
  bestCodec: VideoCodecFamily
  videoBytes: number
}

/** One entry per nominal tier the video actually offers (best stream of each tier). */
export function tierFacts(media: CanonicalMedia | null | undefined): TierFact[] {
  if (!media) return []
  const dur = media.summary.durationSeconds
  const byTier = new Map<number, VideoStreamFact[]>()
  for (const v of media.videoStreams) {
    if (v.nominalTier <= 0) continue
    const list = byTier.get(v.nominalTier) ?? []
    list.push(v)
    byTier.set(v.nominalTier, list)
  }
  return [...byTier.entries()]
    .sort((a, b) => b[0] - a[0])
    .map(([tier, list]) => {
      const sorted = sortVideoStreamsDesc(list)
      const fps = Math.max(...sorted.map((v) => v.fps ?? 0)) || null
      const hdr = sorted.some((v) => v.dynamicRange !== 'sdr' && v.dynamicRange !== 'unknown')
      const bestCodec = sorted[0]?.codecFamily ?? 'unknown'
      const sizes = sorted.map((v) => streamSize(v, dur)).filter((x) => x > 0)
      return { tier, fps, hdr, bestCodec, videoBytes: sizes.length ? Math.min(...sizes) : 0 }
    })
}

export function isHdr(v: VideoStreamFact | undefined): boolean {
  return !!v && v.dynamicRange !== 'sdr' && v.dynamicRange !== 'unknown'
}

export interface AudioLanguageFact {
  code: string
  isOriginal: boolean
  streams: AudioStreamFact[]
}

/** Distinct audio languages offered by the video (original first). */
export function audioLanguages(media: CanonicalMedia | null | undefined): AudioLanguageFact[] {
  if (!media) return []
  const map = new Map<string, AudioLanguageFact>()
  for (const a of media.audioStreams) {
    const code = a.languageCode ?? 'und'
    const entry = map.get(code) ?? { code, isOriginal: false, streams: [] }
    entry.streams.push(a)
    if (a.role === 'original' || (media.originalLanguage && code.split('-')[0] === media.originalLanguage.split('-')[0])) entry.isOriginal = true
    map.set(code, entry)
  }
  return [...map.values()].sort((a, b) => Number(b.isOriginal) - Number(a.isOriginal))
}

export function subtitleGroups(media: CanonicalMedia | null | undefined): { manual: SubtitleTrackFact[]; asr: SubtitleTrackFact[]; translated: SubtitleTrackFact[] } {
  const tracks = media?.subtitleTracks ?? []
  return {
    manual: tracks.filter((s) => s.sourceKind === 'manual'),
    asr: tracks.filter((s) => s.sourceKind === 'asr'),
    translated: tracks.filter((s) => s.sourceKind === 'auto_translated'),
  }
}

export { isVideoDeliver }
