import type {
  AudioCodecFamily,
  AudioExtractPreset,
  AudioTrackRole,
  ContainerKind,
  DynamicRangeKind,
  SubtitleSourceKind,
  VideoCodecFamily,
} from '../contracts/generated'
import { currentLang, t, td } from '../i18n'
import type { CoverMode, Deliver, SubMode, TierChoice } from '../domain/mediaConfig'

/**
 * Enum → user copy (spec §9.2). Enum values are never interpolated into templates directly;
 * missing mappings fall back to a generic label and are logged once so they get catalogued.
 */
const warned = new Set<string>()
export function reportUnmapped(kind: string, value: string): void {
  const key = `${kind}:${value}`
  if (warned.has(key)) return
  warned.add(key)
  console.warn(`[presentation] unmapped ${kind} value "${value}" — add copy to i18n (enum/diag/notify)`)
}

/** `enum.<Enum>.<value>` lookup with a generic fallback. */
export function enumLabel(enumName: string, value: string | null | undefined): string {
  if (value === null || value === undefined) return '—'
  const hit = td(`enum.${enumName}.${value}`)
  if (hit !== undefined) return hit
  reportUnmapped(`enum.${enumName}`, value)
  return t('common.unknown')
}

export const deliverLabel = (d: Deliver): string => enumLabel('Deliver', d)
export const roleLabel = (r: AudioTrackRole): string => enumLabel('AudioTrackRole', r)
export const subtitleSourceLabel = (s: SubtitleSourceKind): string => enumLabel('SubtitleSourceKind', s)
export const dynamicRangeLabel = (d: DynamicRangeKind): string => enumLabel('DynamicRangeKind', d)
export const containerLabel = (c: ContainerKind): string => enumLabel('ContainerKind', c)
export const videoCodecLabel = (c: VideoCodecFamily): string => enumLabel('VideoCodecFamily', c)
export const audioCodecLabel = (c: AudioCodecFamily): string => enumLabel('AudioCodecFamily', c)
export const audioPresetLabel = (p: AudioExtractPreset): string => enumLabel('AudioExtractPreset', p)
export const subModeLabel = (m: SubMode): string => enumLabel('SubMode', m)
export const coverModeLabel = (m: CoverMode): string => enumLabel('CoverMode', m)

export function tierCapLabel(tier: TierChoice): string {
  return tier === 'best' ? t('options.tier.best') : t('options.tier.cap', { tier: tierShortName(tier) })
}

/** 2160 → “4K”, 1440 → “2K”, else “1080p”. */
export function tierShortName(tier: number): string {
  if (tier >= 4320) return '8K'
  if (tier >= 2160) return '4K'
  if (tier >= 1440) return '2K'
  return `${tier}p`
}

/** Quality card title: “1080p 全高清”. */
export function tierTitle(tier: number): string {
  const name = tier >= 4320 ? 'uhd8k' : tier >= 2160 ? 'uhd' : tier >= 1440 ? 'qhd' : tier >= 1080 ? 'fhd' : tier >= 720 ? 'hd' : 'sd'
  return t('quality.title', { tier, name: td(`quality.names.${name}`) ?? '' })
}

export function tierDescription(tier: number): string {
  const key = tier >= 2160 ? 'uhd' : tier >= 1440 ? 'qhd' : tier >= 1080 ? 'fhd' : tier >= 720 ? 'hd' : 'sd'
  return td(`quality.desc.${key}`) ?? ''
}

let displayNames: Intl.DisplayNames | null = null
let displayNamesLang = ''
/** Language code → localized language name (“zh-Hans” → “中文（简体）” / “Chinese (Simplified)”). */
export function languageName(code: string | null | undefined): string {
  if (!code || code === 'und') return t('common.unknownLanguage')
  try {
    if (!displayNames || displayNamesLang !== currentLang.value) {
      displayNames = new Intl.DisplayNames([currentLang.value], { type: 'language' })
      displayNamesLang = currentLang.value
    }
    return displayNames.of(code) ?? code
  } catch {
    return code
  }
}
