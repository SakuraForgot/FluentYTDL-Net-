import type { QualityBadgeSpec } from '@/presentation/badges'

/** Facts (resolution, codec, fps, container) stay neutral. Colour is kept for things that carry a verdict. */
const VERDICT_KEYS = new Set(['damaged', 'pot', 'drm', 'lvl', 'detect'])

const VERDICT_TONES: Partial<Record<QualityBadgeSpec['tone'], string>> = {
  green: 'bg-[var(--success-bg)] text-[var(--success)]',
  orange: 'bg-[var(--caution-bg)] text-[var(--caution)]',
  red: 'bg-[var(--critical-bg)] text-[var(--critical)]',
}

const NEUTRAL = 'bg-[var(--muted)] text-[var(--text-2)]'

export function AppQualityBadge({
  badge,
  compact = false,
  className = '',
}: {
  badge: QualityBadgeSpec
  compact?: boolean
  className?: string
}) {
  const tone = badge.key === 'custom'
    ? 'bg-[var(--accent-soft)] text-[var(--accent-text)]'
    : ((VERDICT_KEYS.has(badge.key) && VERDICT_TONES[badge.tone]) || NEUTRAL)

  return (
    <span
      className={`inline-flex shrink-0 items-center rounded-(--radius-item) text-[12px] leading-[18px] font-medium ${
        compact ? 'px-1.5' : 'px-2 py-px'
      } ${tone} ${className}`}
    >
      {badge.text}
    </span>
  )
}
