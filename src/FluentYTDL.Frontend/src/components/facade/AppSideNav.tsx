import type { ReactNode } from 'react'
import { SegmentedControl, SegmentedControlItem } from '@ui-sdk/react/segmented-control'
import { GlassLens } from '@/components/liquid-glass'
import { useSkinStore } from '@/stores/useSkinStore'

export interface NavItem<T extends string> {
  value: T
  label: string
  icon: ReactNode
  badge?: number | null
  badgeTone?: 'accent' | 'critical'
}

/** Count on a navigation item. `corner`: on the icon itself, where there is no room beside the label. */
export function NavBadge({ item, corner = false }: { item: NavItem<string>; corner?: boolean }) {
  if (!item.badge) return null
  const tone = item.badgeTone === 'critical' ? 'bg-[var(--critical)] text-white dark:text-black' : 'bg-[var(--accent)] text-[var(--accent-fg)]'
  return (
    <span
      className={`grid place-items-center rounded-full font-semibold tabular-nums ${tone} ${
        corner ? 'absolute -top-1.5 -right-2 h-4 min-w-4 px-1 text-[10px] leading-none' : 'relative z-20 ml-auto h-5 min-w-5 px-1.5 text-[12px] leading-none'
      }`}
    >
      {item.badge}
    </span>
  )
}

/** The items of the side bar. In Liquid Glass the selection travels as a lens. */
export function AppSideNav<T extends string>({
  items,
  value,
  onValueChange,
  compact = false,
  'aria-label': ariaLabel,
}: {
  items: readonly NavItem<T>[]
  value: T
  onValueChange: (next: T) => void
  compact?: boolean
  'aria-label': string
}) {
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')
  const layout = compact ? 'justify-center px-0' : 'justify-start gap-3.5 px-3'

  if (!isGlass) {
    return (
      <div role="radiogroup" aria-label={ariaLabel} className="flex flex-col gap-1">
        {items.map((item) => {
          const selected = item.value === value
          return (
            <button
              key={item.value}
              type="button"
              role="radio"
              aria-checked={selected}
              aria-label={item.label}
              title={compact ? item.label : undefined}
              onClick={() => onValueChange(item.value)}
              className={`relative flex h-10 w-full cursor-pointer items-center rounded-(--radius-control) text-[14px] text-[var(--text-1)] transition-colors duration-[83ms] ease-linear hover:bg-[var(--hover)] active:bg-[var(--pressed)] focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-[var(--accent)] ${layout} ${selected ? 'bg-[var(--hover)]' : ''}`}
            >
              {selected && <span aria-hidden="true" className="absolute left-0 h-[18px] w-[3px] rounded-full bg-[var(--accent)]" />}
              <span className="relative shrink-0">
                {item.icon}
                {compact && <NavBadge item={item} corner />}
              </span>
              {!compact && <span className="truncate">{item.label}</span>}
              {!compact && <NavBadge item={item} />}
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
      orientation="vertical"
      data-glass-host=""
      className="relative isolate flex flex-col items-stretch gap-1"
    >
      <GlassLens value={value} orientation="vertical" />
      {items.map((item) => {
        const selected = item.value === value
        return (
          <SegmentedControlItem
            key={item.value}
            value={item.value}
            aria-label={item.label}
            title={compact ? item.label : undefined}
            className={`relative inline-flex h-11 cursor-pointer items-center rounded-[14px] text-[14px] font-medium whitespace-nowrap outline-none select-none focus-visible:ring-2 focus-visible:ring-[var(--accent)] ${layout} ${
              selected ? 'text-[var(--accent-text)] [[data-glass-traveling]_&]:text-[var(--text-1)]' : 'text-[var(--text-1)]'
            }`}
          >
            {selected && (
              <span
                aria-hidden="true"
                data-glass-highlight=""
                className="absolute inset-0 rounded-[14px] bg-[rgba(118,118,128,0.14)] [[data-glass-moving]_&]:opacity-0 dark:bg-[rgba(118,118,128,0.3)]"
              />
            )}
            <span className="relative z-20 shrink-0">
              {item.icon}
              {compact && <NavBadge item={item} corner />}
            </span>
            {!compact && <span className="relative z-20 truncate">{item.label}</span>}
            {!compact && <NavBadge item={item} />}
          </SegmentedControlItem>
        )
      })}
    </SegmentedControl>
  )
}
