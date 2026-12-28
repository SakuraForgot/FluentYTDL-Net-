// Words for the picture of an inspected file: frame rate, colour depth and HDR.
import type { MediaStreamInspectionRecord } from '../contracts/generated'
import { t } from '../i18n'
import { enumLabel } from './enums'

function transferLabel(transfer: string | null | undefined): string {
  if (!transfer) return ''
  if (transfer === 'smpte2084') return enumLabel('DynamicRangeKind', 'hdr10')
  if (transfer === 'arib-std-b67') return enumLabel('DynamicRangeKind', 'hlg')
  return transfer.toUpperCase()
}

export function pictureFacts(s: MediaStreamInspectionRecord): string {
  return [
    s.frameRate ? t('inspector.frameRate', { rate: s.frameRate }) : '',
    s.bitDepth ? t('inspector.bitDepth', { bits: s.bitDepth }) : '',
    transferLabel(s.colorTransfer),
    s.dolbyVisionProfile ? t('inspector.dolbyVision', { profile: s.dolbyVisionProfile }) : '',
    s.maxLuminanceNits ? t('inspector.maxLuminance', { nits: s.maxLuminanceNits }) : '',
  ]
    .filter(Boolean)
    .join(' · ')
}
