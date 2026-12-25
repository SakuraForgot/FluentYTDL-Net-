import type {
  AudioCodecFamily,
  AudioStreamFact,
  AudioTrackRole,
  DynamicRangeKind,
  TaskRecord,
  VideoCodecFamily,
  VideoStreamFact,
} from '../contracts/generated'
import type { MessageKey, MessageVars } from '../i18n'

export type BadgeTone = 'gold' | 'purple' | 'blue' | 'green' | 'orange' | 'red' | 'gray'

export interface QualityBadgeSpec {
  key: string
  text: string
  tone: BadgeTone
}

export type BadgeTranslator = (key: MessageKey, params?: MessageVars) => string

export function tierBadge(nominalTier: number): QualityBadgeSpec | null {
  if (!Number.isFinite(nominalTier) || nominalTier <= 0) return null
  if (nominalTier >= 4320) return { key: 'tier', text: '8K', tone: 'gold' }
  if (nominalTier >= 2160) return { key: 'tier', text: '4K', tone: 'gold' }
  if (nominalTier >= 1440) return { key: 'tier', text: '2K', tone: 'purple' }
  if (nominalTier >= 1080) return { key: 'tier', text: 'FHD', tone: 'blue' }
  if (nominalTier >= 720) return { key: 'tier', text: 'HD', tone: 'green' }
  return { key: 'tier', text: `${nominalTier}p`, tone: 'gray' }
}

export function dynamicRangeBadge(dr: DynamicRangeKind | null | undefined): QualityBadgeSpec | null {
  switch (dr) {
    case 'dolby_vision':
      return { key: 'dr', text: 'DV', tone: 'purple' }
    case 'hdr10_plus':
      return { key: 'dr', text: 'HDR10+', tone: 'purple' }
    case 'hdr10':
      return { key: 'dr', text: 'HDR10', tone: 'purple' }
    case 'hlg':
      return { key: 'dr', text: 'HLG', tone: 'purple' }
    default:
      return null
  }
}

export function fpsBadge(fps: number | null | undefined): QualityBadgeSpec | null {
  if (!fps || !Number.isFinite(fps)) return null
  const rounded = Math.round(fps)
  if (rounded <= 30) return null
  return { key: 'fps', text: `${rounded}fps`, tone: 'orange' }
}

export function videoCodecBadge(codec: VideoCodecFamily | null | undefined): QualityBadgeSpec | null {
  switch (codec) {
    case 'av1':
      return { key: 'vcodec', text: 'AV1', tone: 'green' }
    case 'vp9':
      return { key: 'vcodec', text: 'VP9', tone: 'blue' }
    case 'hevc':
      return { key: 'vcodec', text: 'HEVC', tone: 'purple' }
    case 'avc1':
      return { key: 'vcodec', text: 'H.264', tone: 'gray' }
    default:
      return null
  }
}

export function audioCodecBadge(codec: AudioCodecFamily | null | undefined): QualityBadgeSpec | null {
  switch (codec) {
    case 'flac':
      return { key: 'acodec', text: 'FLAC', tone: 'gold' }
    case 'eac3':
      return { key: 'acodec', text: 'E-AC3', tone: 'purple' }
    case 'ac3':
      return { key: 'acodec', text: 'AC3', tone: 'purple' }
    case 'opus':
      return { key: 'acodec', text: 'Opus', tone: 'green' }
    case 'aac':
      return { key: 'acodec', text: 'AAC', tone: 'blue' }
    case 'mp3':
      return { key: 'acodec', text: 'MP3', tone: 'gray' }
    case 'vorbis':
      return { key: 'acodec', text: 'Vorbis', tone: 'gray' }
    default:
      return null
  }
}

export function audioRoleBadge(role: AudioTrackRole | null | undefined, t: BadgeTranslator): QualityBadgeSpec | null {
  switch (role) {
    case 'original':
      return { key: 'role', text: t('enum.AudioTrackRole.original'), tone: 'gold' }
    case 'dub':
      return { key: 'role', text: t('enum.AudioTrackRole.dub'), tone: 'blue' }
    case 'descriptive':
      return { key: 'role', text: t('enum.AudioTrackRole.descriptive'), tone: 'orange' }
    default:
      return null
  }
}

export function streamHealthBadges(
  stream: Pick<VideoStreamFact | AudioStreamFact, 'isDamagedOrBroken' | 'isMissingPot' | 'hasMaybeDrm'>,
  t: BadgeTranslator,
): QualityBadgeSpec[] {
  const list: QualityBadgeSpec[] = []
  if (stream.isDamagedOrBroken) {
    list.push({ key: 'damaged', text: t('config.proDamaged'), tone: 'red' })
  }
  if (stream.isMissingPot) {
    list.push({ key: 'pot', text: t('config.proMissingPot'), tone: 'orange' })
  }
  if (stream.hasMaybeDrm) {
    list.push({ key: 'drm', text: 'DRM?', tone: 'orange' })
  }
  return list
}

export function videoStreamBadges(
  v: VideoStreamFact,
  t: BadgeTranslator,
  opts: { includeTier?: boolean; includeBundled?: boolean } = {},
): QualityBadgeSpec[] {
  const { includeTier = true, includeBundled = true } = opts
  const out: QualityBadgeSpec[] = []
  const tb = includeTier ? tierBadge(v.nominalTier) : null
  if (tb) out.push(tb)
  const dr = dynamicRangeBadge(v.dynamicRange)
  if (dr) out.push(dr)
  const fps = fpsBadge(v.fps)
  if (fps) out.push(fps)
  const vc = videoCodecBadge(v.codecFamily)
  if (vc) out.push(vc)
  if (includeBundled && v.hasBundledAudio) {
    out.push({ key: 'muxed', text: t('config.proMuxedTag'), tone: 'blue' })
  }
  out.push(...streamHealthBadges(v, t))
  return out
}

export function audioStreamBadges(a: AudioStreamFact, t: BadgeTranslator): QualityBadgeSpec[] {
  const out: QualityBadgeSpec[] = []
  const ac = audioCodecBadge(a.codecFamily)
  if (ac) out.push(ac)
  if ((a.channels ?? 0) >= 6) {
    out.push({ key: 'ch', text: a.channels === 6 ? '5.1' : `${a.channels}ch`, tone: 'purple' })
  }
  const role = audioRoleBadge(a.role, t)
  if (role) out.push(role)
  out.push(...streamHealthBadges(a, t))
  return out
}

export function taskStreamBadge(task: TaskRecord, t: BadgeTranslator): QualityBadgeSpec | null {
  if (task.status === 'downloading' && task.activeStreamKind) {
    switch (task.activeStreamKind) {
      case 'video':
        return { key: 'stream', text: t('tasks.streamBadgeVideo'), tone: 'blue' }
      case 'audio':
        return {
          key: 'stream',
          text:
            task.activeStreamTotal && task.activeStreamTotal > 1
              ? t('tasks.streamBadgeAudioMulti', {
                  index: task.activeStreamIndex ?? 1,
                  total: task.activeStreamTotal,
                })
              : t('tasks.streamBadgeAudio'),
          tone: 'green',
        }
      case 'muxed':
        return { key: 'stream', text: t('tasks.streamBadgeMuxed'), tone: 'purple' }
      case 'subtitle':
        return { key: 'stream', text: t('tasks.streamBadgeSubtitle'), tone: 'orange' }
      case 'cover':
        return { key: 'stream', text: t('tasks.streamBadgeCover'), tone: 'gold' }
    }
  }
  if (task.status === 'postprocessing') {
    return {
      key: 'pp',
      text: task.activePostProcessKind
        ? t(`enum.TaskPostProcessKind.${task.activePostProcessKind}` as MessageKey)
        : t('enum.TaskStatusKind.postprocessing'),
      tone: 'purple',
    }
  }
  return null
}
