import { useSkinStore } from '@/stores/useSkinStore'

export function AppProgressBar({
  value,
  indeterminate = false,
  tone = 'active',
  thick = false,
  className = '',
}: {
  value: number
  indeterminate?: boolean
  tone?: 'active' | 'paused' | 'success' | 'error'
  thick?: boolean
  className?: string
}) {
  const skinMaterial = useSkinStore((s) => s.material)
  const isGlass = skinMaterial === 'liquid_glass'
  const pct = Math.max(0, Math.min(100, Number.isFinite(value) ? value : 0))

  const barBg =
    tone === 'paused'
      ? 'bg-[var(--text-3)]'
      : tone === 'success'
        ? 'bg-[var(--success)]'
        : tone === 'error'
          ? 'bg-[var(--critical)]'
          : isGlass
            ? 'bg-gradient-to-r from-[#007aff] to-[#38bdf8] shadow-[0_0_10px_rgba(0,122,255,0.35)]'
            : 'bg-[var(--accent)]'

  const trackClass = isGlass
    ? `${thick ? 'h-[10px]' : 'h-2'} rounded-full bg-black/[0.07] ring-1 ring-inset ring-black/[0.06] shadow-[inset_0_1px_2px_rgba(15,23,42,0.12)] dark:bg-white/[0.10] dark:ring-white/[0.10]`
    : `rounded-full bg-[var(--track)] ${thick ? 'h-2' : 'h-1.5'}`

  const barSheen = isGlass
    ? "after:pointer-events-none after:absolute after:inset-x-1 after:top-[1px] after:h-[2px] after:rounded-full after:bg-white/55 after:content-['']"
    : ''

  return (
    <div
      role="progressbar"
      aria-valuenow={indeterminate ? undefined : Math.round(pct)}
      aria-valuemin={0}
      aria-valuemax={100}
      className={`relative overflow-hidden ${trackClass} ${className}`}
    >
      <div
        className={`absolute inset-y-0 left-0 rounded-full transition-[width] duration-300 ease-out ${barBg} ${barSheen} ${
          indeterminate ? 'w-1/3 animate-pulse' : ''
        }`}
        style={indeterminate ? undefined : { width: `${pct}%` }}
      />
    </div>
  )
}
