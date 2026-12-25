import type { ReactNode } from 'react'
import { SegmentedControl, SegmentedControlItem } from '@ui-sdk/react/segmented-control'
import { GlassLens } from '@/components/liquid-glass'
import { useSkinStore } from '@/stores/useSkinStore'

export interface NavLensItem<T extends string> {
  value: T
  label: string
  icon: ReactNode
  badge?: number | null
  badgeTone?: 'accent' | 'critical'
}

/**
 * Primary navigation bar powered directly by upstream `SegmentedControl` + `GlassLens`.
 * Reproduces the exact F1 reference bottom dock (`片库 | 档案 | 收藏 | 队列`) & vertical rail
 * lens refraction where dragging/clicking expands a magnifying chromatic glass droplet across tabs.
 */
export function AppNavLensBar<T extends string>({
  items,
  value,
  onValueChange,
  orientation,
  compact = false,
  'aria-label': ariaLabel,
}: {
  items: readonly NavLensItem<T>[]
  value: T
  onValueChange: (next: T) => void
  orientation: 'horizontal' | 'vertical'
  compact?: boolean
  'aria-label': string
}) {
  const skinMaterial = useSkinStore((s) => s.material)
  const isHorizontal = orientation === 'horizontal'

  if (skinMaterial !== 'liquid_glass') {
    return (
      <div
        role="radiogroup"
        aria-label={ariaLabel}
        className={`flex ${isHorizontal ? 'items-center gap-1 rounded-[7px] border border-[var(--stroke)] bg-[var(--control-bg)] p-1 shadow-[var(--shadow-card)]' : 'flex-col gap-1'}`}
      >
        {items.map((item) => {
          const selected = item.value === value
          return (
            <button
              key={item.value}
              type="button"
              role="radio"
              aria-checked={selected}
              onClick={() => onValueChange(item.value)}
              className={`relative flex cursor-pointer items-center rounded-[5px] font-medium transition-colors duration-[83ms] ease-linear focus-visible:outline-2 focus-visible:outline-offset-[-2px] focus-visible:outline-[var(--accent)] ${
                isHorizontal
                  ? 'h-9 min-w-[78px] justify-center gap-2 px-3 text-[13px]'
                  : compact
                    ? 'h-9 justify-center px-0'
                    : 'h-9 w-full justify-start gap-2.5 px-3 text-[13px]'
              } ${
                selected
                  ? 'bg-[var(--hover)] text-[var(--text-1)]'
                  : 'text-[var(--text-2)] hover:bg-[var(--hover)] hover:text-[var(--text-1)] active:bg-[var(--pressed)]'
              }`}
            >
              {selected && !isHorizontal && (
                <span
                  aria-hidden="true"
                  className="absolute top-1/2 left-0.5 h-4 w-[3px] -translate-y-1/2 rounded-full border-l-[3px] border-solid border-[var(--accent)]"
                />
              )}
              {selected && isHorizontal && (
                <span
                  aria-hidden="true"
                  className="pointer-events-none absolute right-2.5 bottom-0 left-2.5 h-0 rounded-full border-b-[2.5px] border-solid border-[var(--accent)]"
                />
              )}
              <span className="shrink-0">{item.icon}</span>
              {!compact && <span>{item.label}</span>}
              {!compact && item.badge ? (
                <span
                  className={`ml-auto inline-flex h-[18px] min-w-[18px] items-center justify-center rounded-full px-1 text-[11px] font-medium ${
                    item.badgeTone === 'critical'
                      ? 'bg-[var(--critical)] text-white'
                      : 'bg-[var(--accent)] text-[var(--accent-fg)]'
                  }`}
                >
                  {item.badge}
                </span>
              ) : null}
            </button>
          )
        })}
      </div>
    )
  }

  return (
    <SegmentedControl<T>
      aria-label={ariaLabel}
      value={value}
      onValueChange={(next) => {
        if (next !== null) onValueChange(next)
      }}
      orientation={orientation}
      data-glass-host=""
      className={
        isHorizontal
          ? 'relative isolate inline-flex items-center gap-1 rounded-full border border-black/[0.06] bg-white/82 p-1.5 shadow-[var(--shadow-dock)] dark:border-white/[0.11] dark:bg-neutral-900/80'
          : 'relative isolate flex flex-col items-stretch gap-1 rounded-2xl border border-black/[0.06] bg-white/76 p-1.5 shadow-[var(--shadow-panel)] dark:border-white/[0.10] dark:bg-neutral-900/78'
      }
    >
      <GlassLens value={value} orientation={orientation} />
      {items.map((item) => {
        const selected = item.value === value
        return (
          <SegmentedControlItem
            key={item.value}
            value={item.value}
            aria-label={item.label}
            className={`relative inline-flex cursor-pointer font-medium tracking-[0.01em] whitespace-nowrap transition-colors duration-200 outline-none [[data-glass-moving]_&]:transition-none select-none focus-visible:ring-2 focus-visible:ring-[#3291FF] [&_svg]:shrink-0 ${
              isHorizontal
                ? 'h-[50px] min-w-[84px] flex-col items-center justify-center gap-0.5 rounded-full px-4 text-[12.5px]'
                : compact
                  ? 'h-10 items-center justify-center rounded-xl px-0'
                  : 'h-10 items-center justify-start gap-2.5 rounded-xl px-3 text-[13px]'
            } ${
              selected
                ? 'text-[#007aff] dark:text-[#4aa8ff] [[data-glass-traveling]_&]:text-neutral-500 dark:[[data-glass-traveling]_&]:text-neutral-400'
                : 'text-neutral-600 hover:text-neutral-900 dark:text-neutral-300 dark:hover:text-white'
            }`}
          >
            {selected && (
              <span
                aria-hidden
                data-glass-highlight=""
                className={`absolute inset-0 shadow-xs [[data-glass-moving]_&]:opacity-0 ${
                  isHorizontal
                    ? 'rounded-full bg-white/95 dark:bg-neutral-800/95'
                    : 'rounded-xl bg-white/95 dark:bg-neutral-800/95'
                }`}
              />
            )}
            <span className="relative z-20 flex items-center justify-center">
              {item.icon}
              {item.badge ? (
                <span
                  className={`${
                    isHorizontal
                      ? 'absolute -top-1.5 -right-2.5 h-4 min-w-4 rounded-full px-1 text-[10px] leading-4 font-bold'
                      : compact
                        ? 'absolute -top-1 -right-1.5 h-3.5 min-w-3.5 rounded-full px-1 text-[10px] leading-3.5 font-bold'
                        : 'hidden'
                  } text-white ${item.badgeTone === 'critical' ? 'bg-rose-500' : 'bg-[#007aff] dark:bg-[#0a84ff]'}`}
                >
                  {item.badge}
                </span>
              ) : null}
            </span>
            {!compact && <span className="relative z-20">{item.label}</span>}
            {!isHorizontal && !compact && item.badge ? (
              <span
                className={`relative z-20 ml-auto inline-flex h-[18px] min-w-[18px] items-center justify-center rounded-full px-1.5 text-[11px] font-semibold text-white ${
                  item.badgeTone === 'critical' ? 'bg-rose-500' : 'bg-[#007aff] dark:bg-[#0a84ff]'
                }`}
              >
                {item.badge}
              </span>
            ) : null}
          </SegmentedControlItem>
        )
      })}
    </SegmentedControl>
  )
}
