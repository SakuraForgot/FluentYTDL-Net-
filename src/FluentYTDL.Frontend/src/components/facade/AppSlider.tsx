import { RangeSlider } from '@/components/liquid-glass/controls/RangeSlider'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { resolveIsDark } from '@/presentation/theme'

export interface AppSliderProps {
  value: number
  onChange: (value: number) => void
  min?: number
  max?: number
  step?: number
  label: string
  hideLabel?: boolean
  showValue?: boolean
  size?: 'sm' | 'md' | 'lg' | 'xl'
  className?: string
}

export function AppSlider({
  value,
  onChange,
  min = 0,
  max = 100,
  step = 1,
  label,
  hideLabel = false,
  showValue = true,
  size = 'md',
  className = '',
}: AppSliderProps) {
  const skinMaterial = useSkinStore((s) => s.material)
  const settings = useAppStore((s) => s.settings)
  const sysDark = useAppStore((s) => s.systemPrefersDark)
  const theme = resolveIsDark(settings?.theme ?? 'system', sysDark) ? 'dark' : 'light'

  if (skinMaterial === 'liquid_glass') {
    return (
      <div className={/(^|\s)w-/.test(className) ? className : `w-64 max-w-full ${className}`}>
        <RangeSlider
          value={value}
          onChange={onChange}
          min={min}
          max={max}
          step={step}
          label={label}
          theme={theme}
          size={size}
          showValue={showValue}
        />
      </div>
    )
  }

  const pct = max > min ? ((value - min) / (max - min)) * 100 : 0
  const trackNode = (
    <div className="group relative flex h-6 flex-1 items-center">
      <div className="h-1 w-full overflow-hidden rounded-full bg-[var(--track)]">
        <div className="h-full rounded-full bg-[var(--accent)]" style={{ width: `${pct}%` }} />
      </div>
      <div className="pointer-events-none absolute inset-x-[11px] top-1/2 h-0">
        <div
          style={{ left: `${pct}%` }}
          className="absolute top-0 grid size-[22px] -translate-x-1/2 -translate-y-1/2 place-items-center rounded-full border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--card-solid)] shadow-[var(--shadow-card)] group-focus-within:outline-2 group-focus-within:outline-offset-2 group-focus-within:outline-[var(--accent)]"
        >
          <span className="size-3 rounded-full bg-[var(--accent)] transition-transform duration-[120ms] ease-[cubic-bezier(0,0,0,1)] group-hover:scale-[1.18] group-active:scale-[0.84]" />
        </div>
      </div>
      <input
        type="range"
        min={min}
        max={max}
        step={step}
        value={value}
        aria-label={label}
        onChange={(e) => onChange(Number(e.target.value))}
        className="absolute inset-0 h-full w-full cursor-pointer opacity-0"
      />
    </div>
  )

  if (hideLabel) {
    return (
      <div className={`flex w-60 max-w-full items-center gap-3 ${className}`}>
        {trackNode}
        {showValue && <span className="w-7 shrink-0 text-right font-mono text-[12px] text-[var(--text-2)]">{value}</span>}
      </div>
    )
  }

  return (
    <div className={`flex w-64 max-w-full flex-col gap-1.5 ${className}`}>
      <div className="flex items-center justify-between text-[12px] text-[var(--text-2)]">
        <span>{label}</span>
        {showValue && <span className="font-mono">{value}</span>}
      </div>
      {trackNode}
    </div>
  )
}
