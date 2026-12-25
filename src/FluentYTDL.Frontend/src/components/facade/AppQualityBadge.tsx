import type { BadgeTone, QualityBadgeSpec } from '@/presentation/badges'
import { useSkinStore } from '@/stores/useSkinStore'

const TONE_CLASSES: Record<BadgeTone, string> = {
  gold: 'bg-amber-500/12 text-amber-700 border-amber-500/25 dark:bg-amber-400/15 dark:text-amber-300 dark:border-amber-400/30',
  purple: 'bg-violet-500/12 text-violet-700 border-violet-500/25 dark:bg-violet-400/15 dark:text-violet-300 dark:border-violet-400/30',
  blue: 'bg-sky-500/12 text-sky-700 border-sky-500/25 dark:bg-sky-400/15 dark:text-sky-300 dark:border-sky-400/30',
  green: 'bg-emerald-500/12 text-emerald-700 border-emerald-500/25 dark:bg-emerald-400/15 dark:text-emerald-300 dark:border-emerald-400/30',
  orange: 'bg-orange-500/12 text-orange-700 border-orange-500/25 dark:bg-orange-400/15 dark:text-orange-300 dark:border-orange-400/30',
  red: 'bg-rose-500/12 text-rose-700 border-rose-500/25 dark:bg-rose-400/15 dark:text-rose-300 dark:border-rose-400/30',
  gray: 'bg-slate-500/10 text-slate-700 border-slate-500/20 dark:bg-white/10 dark:text-slate-300 dark:border-white/15',
}

const GLASS_TONE_CLASSES: Record<BadgeTone, string> = {
  gold: 'bg-amber-400/18 text-amber-800 border-amber-400/40 dark:bg-amber-400/20 dark:text-amber-200 dark:border-amber-300/35',
  purple: 'bg-violet-400/18 text-violet-800 border-violet-400/40 dark:bg-violet-400/20 dark:text-violet-200 dark:border-violet-300/35',
  blue: 'bg-sky-400/18 text-sky-800 border-sky-400/40 dark:bg-sky-400/22 dark:text-sky-200 dark:border-sky-300/35',
  green: 'bg-emerald-400/18 text-emerald-800 border-emerald-400/40 dark:bg-emerald-400/20 dark:text-emerald-200 dark:border-emerald-300/35',
  orange: 'bg-orange-400/18 text-orange-800 border-orange-400/40 dark:bg-orange-400/20 dark:text-orange-200 dark:border-orange-300/35',
  red: 'bg-rose-400/18 text-rose-800 border-rose-400/40 dark:bg-rose-400/20 dark:text-rose-200 dark:border-rose-300/35',
  gray: 'bg-white/55 text-slate-700 border-white/70 dark:bg-white/12 dark:text-slate-200 dark:border-white/20',
}

export function AppQualityBadge({
  badge,
  compact = false,
  className = '',
}: {
  badge: QualityBadgeSpec
  compact?: boolean
  className?: string
}) {
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')
  const radii = isGlass ? 'rounded-full' : 'rounded-[4px]'
  const pad = compact ? 'px-1.5 py-px text-[11px] leading-4' : 'px-2 py-0.5 text-[11px] leading-4'
  const glassChrome = isGlass
    ? 'backdrop-blur-md font-medium shadow-[inset_0_1px_0_rgba(255,255,255,0.65),0_1px_2px_rgba(15,23,42,0.05)] dark:shadow-[inset_0_1px_0_rgba(255,255,255,0.18)]'
    : 'font-semibold'

  return (
    <span
      className={`inline-flex shrink-0 items-center border tracking-tight ${radii} ${pad} ${glassChrome} ${
        isGlass ? GLASS_TONE_CLASSES[badge.tone] : TONE_CLASSES[badge.tone]
      } ${className}`}
    >
      {badge.text}
    </span>
  )
}
