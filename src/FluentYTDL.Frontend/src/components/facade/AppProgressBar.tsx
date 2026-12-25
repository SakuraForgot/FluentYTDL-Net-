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
            ? 'bg-[#007aff] dark:bg-[#0a84ff]'
            : 'bg-[var(--accent)]'

  const trackClass = `rounded-full bg-[var(--track)] ${thick ? 'h-1.5' : 'h-1'}`

  return (
    <div
      role="progressbar"
      aria-valuenow={indeterminate ? undefined : Math.round(pct)}
      aria-valuemin={0}
      aria-valuemax={100}
      className={`relative overflow-hidden ${trackClass} ${className}`}
    >
      <div
        className={`absolute inset-y-0 left-0 rounded-full transition-[width] duration-300 ease-out ${barBg} ${
          indeterminate ? 'w-1/3 animate-pulse' : ''
        }`}
        style={indeterminate ? undefined : { width: `${pct}%` }}
      />
    </div>
  )
}
