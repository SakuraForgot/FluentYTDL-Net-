import { currentLang, t } from '../i18n'

/**
 * Locale-aware formatting helpers (spec §9.4). All sizes, speeds, durations and dates shown in
 * the UI go through here so they follow the interface language.
 */

function nf(options: Intl.NumberFormatOptions): Intl.NumberFormat {
  return new Intl.NumberFormat(currentLang.value, options)
}

/** Decimal units (MB = 10^6), matching how download sizes are commonly presented. */
export function formatBytes(bytes: number | null | undefined): string {
  if (bytes === null || bytes === undefined || !Number.isFinite(bytes) || bytes < 0) return '—'
  if (bytes >= 1e9) return `${nf({ maximumFractionDigits: 2, minimumFractionDigits: 2 }).format(bytes / 1e9)} GB`
  if (bytes >= 1e6) return `${nf({ maximumFractionDigits: 0 }).format(bytes / 1e6)} MB`
  if (bytes >= 1e3) return `${nf({ maximumFractionDigits: 0 }).format(bytes / 1e3)} KB`
  return `${nf({ maximumFractionDigits: 0 }).format(Math.max(0, bytes))} B`
}

export function formatApproxBytes(bytes: number | null | undefined): string {
  if (bytes === null || bytes === undefined || !Number.isFinite(bytes) || bytes <= 0) return '—'
  return t('fmt.approx', { value: formatBytes(bytes) })
}

export function formatSpeed(bytesPerSec: number | null | undefined): string {
  if (!bytesPerSec || !Number.isFinite(bytesPerSec) || bytesPerSec <= 0) return '—'
  if (bytesPerSec >= 1e6) return `${nf({ maximumFractionDigits: 1, minimumFractionDigits: 1 }).format(bytesPerSec / 1e6)} MB/s`
  return `${nf({ maximumFractionDigits: 0 }).format(bytesPerSec / 1e3)} KB/s`
}

export function formatBitrate(kbps: number | null | undefined): string {
  if (!kbps || !Number.isFinite(kbps)) return '—'
  return `${nf({ maximumFractionDigits: 0 }).format(kbps)} kbps`
}

export function formatMbps(kbps: number | null | undefined): string {
  if (!kbps || !Number.isFinite(kbps)) return '—'
  return `${nf({ maximumFractionDigits: 1, minimumFractionDigits: 1 }).format(kbps / 1000)} Mbps`
}

/** Clock-style duration: 12:48 / 1:02:03. */
export function formatClock(seconds: number | null | undefined): string {
  if (seconds === null || seconds === undefined || !Number.isFinite(seconds) || seconds < 0) return '--:--'
  const s = Math.max(0, Math.round(seconds))
  const h = Math.floor(s / 3600)
  const m = Math.floor((s % 3600) / 60)
  const x = s % 60
  return `${h ? `${h}:${String(m).padStart(2, '0')}` : m}:${String(x).padStart(2, '0')}`
}

export function parseClock(text: string): number | null {
  const parts = String(text).trim().split(':')
  if (parts.length === 0 || parts.length > 3 || parts.some((p) => p.trim() === '')) return null
  const nums = parts.map(Number)
  if (nums.some((n) => !Number.isFinite(n) || n < 0)) return null
  return nums.reduce((acc, v) => acc * 60 + v, 0)
}

/** Human remaining time: “1 分 20 秒” / “1 min 20 s”. */
export function formatRemaining(seconds: number | null | undefined): string {
  if (seconds === null || seconds === undefined || !Number.isFinite(seconds) || seconds < 0) return '—'
  const s = Math.round(seconds)
  const h = Math.floor(s / 3600)
  const m = Math.floor((s % 3600) / 60)
  const x = s % 60
  if (h > 0) return t('fmt.hoursMinutes', { h, m })
  if (m > 0) return t('fmt.minutesSeconds', { m, s: x })
  return t('fmt.seconds', { s: x })
}

function startOfDay(d: Date): number {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime()
}

/** “今天 14:02” / “昨天 21:40” / “11月14日”. */
export function formatWhen(input: number | string | Date | null | undefined): string {
  if (input === null || input === undefined) return '—'
  const d = input instanceof Date ? input : new Date(input)
  if (Number.isNaN(d.getTime())) return '—'
  const now = new Date()
  const time = new Intl.DateTimeFormat(currentLang.value, { hour: '2-digit', minute: '2-digit', hour12: false }).format(d)
  const diffDays = Math.round((startOfDay(now) - startOfDay(d)) / 86_400_000)
  if (diffDays === 0) return t('fmt.today', { time })
  if (diffDays === 1) return t('fmt.yesterday', { time })
  const sameYear = d.getFullYear() === now.getFullYear()
  return new Intl.DateTimeFormat(currentLang.value, sameYear ? { month: 'short', day: 'numeric' } : { year: 'numeric', month: 'short', day: 'numeric' }).format(d)
}

export function formatTime(input: number | string | Date): string {
  const d = input instanceof Date ? input : new Date(input)
  return new Intl.DateTimeFormat(currentLang.value, { hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false }).format(d)
}

export function formatDate(input: string | null | undefined): string {
  if (!input) return ''
  const d = new Date(input)
  if (Number.isNaN(d.getTime())) return input
  return new Intl.DateTimeFormat(currentLang.value, { year: 'numeric', month: 'short', day: 'numeric' }).format(d)
}

export function formatPercent(ratio: number): string {
  return nf({ style: 'percent', maximumFractionDigits: 0 }).format(Math.max(0, Math.min(1, ratio)))
}

export function formatCount(n: number): string {
  return nf({ maximumFractionDigits: 0 }).format(n)
}

/** Lists joined with the locale's list separator: “中文、英语” / “Chinese, English”. */
export function formatList(items: readonly string[]): string {
  return items.join(t('fmt.listSep'))
}

/** Throttles a numeric display so speeds / ETAs refresh at most 4×/s (spec §6 “数字”). */
export function createThrottle(ms = 250) {
  let last = 0
  let cached: string | null = null
  return (compute: () => string): string => {
    const now = performance.now()
    if (cached === null || now - last >= ms) {
      cached = compute()
      last = now
    }
    return cached
  }
}
