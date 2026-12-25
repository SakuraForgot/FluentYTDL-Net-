import type { ReactNode } from 'react'
import { GlassTabs, type GlassTabOption } from '@/components/liquid-glass'
import { useSkinStore } from '@/stores/useSkinStore'

export interface AppTabOption<T extends string> extends GlassTabOption<T> {
  disabled?: boolean
}

export interface AppTabsProps<T extends string> {
  options: readonly AppTabOption<T>[]
  value: T
  onValueChange: (value: T) => void
  'aria-label': string
  orientation?: 'horizontal' | 'vertical'
  size?: 'sm' | 'md' | 'lg'
  /** 'pill': subtle white/dark lens highlight; 'accent': saturated Apple systemBlue pill (F1TV | Sky Sports). */
  variant?: 'pill' | 'accent'
  className?: string
}

export function AppTabs<T extends string>({
  options,
  value,
  onValueChange,
  orientation = 'horizontal',
  size = 'md',
  variant = 'pill',
  className = '',
  ...rest
}: AppTabsProps<T>) {
  const skinMaterial = useSkinStore((s) => s.material)

  if (skinMaterial === 'liquid_glass') {
    const highlightClassName =
      variant === 'accent'
        ? 'bg-[#007aff] dark:bg-[#0a84ff] shadow-xs'
        : 'bg-white dark:bg-white/18 shadow-xs'

    const accentOverride =
      variant === 'accent'
        ? '[&_[role=radio][aria-checked=true]]:!text-white [&_[role=radio][aria-checked=true]]:[[data-glass-traveling]_&]:!text-neutral-600 dark:[&_[role=radio][aria-checked=true]]:[[data-glass-traveling]_&]:!text-neutral-300'
        : 'dark:[&_[role=radio][aria-checked=true]]:!text-white dark:[&_[role=radio][aria-checked=true]]:[[data-glass-traveling]_&]:!text-neutral-300'

    const trackClass =
      'border border-white/55 bg-white/45! shadow-[inset_0_1px_1px_rgba(15,23,42,0.05),0_4px_14px_rgba(15,23,42,0.04)] dark:border-white/[0.12] dark:bg-white/[0.07]! dark:shadow-none'

    return (
      <GlassTabs
        aria-label={rest['aria-label']}
        options={options}
        value={value}
        onValueChange={onValueChange}
        orientation={orientation}
        size={size}
        highlightClassName={highlightClassName}
        className={`${trackClass} ${accentOverride} ${className}`}
      />
    )
  }

  const padSize = size === 'lg' ? 'h-9 px-4 text-sm' : size === 'sm' ? 'h-7 px-3 text-xs' : 'h-8 px-3.5 text-[13px]'
  return (
    <div
      role="tablist"
      aria-orientation={orientation}
      aria-label={rest['aria-label']}
      className={`inline-flex ${orientation === 'vertical' ? 'flex-col items-stretch' : 'items-center'} gap-1 rounded-[7px] border border-[var(--stroke)] bg-[var(--card-alt)] p-1 ${className}`}
    >
      {options.map((o) => {
        const selected = o.value === value
        return (
          <button
            key={o.value}
            type="button"
            role="tab"
            aria-selected={selected}
            disabled={o.disabled}
            onClick={() => onValueChange(o.value)}
            className={`relative inline-flex cursor-pointer items-center ${
              orientation === 'vertical' ? 'justify-start px-3.5' : 'justify-center'
            } gap-1.5 rounded-[5px] font-medium whitespace-nowrap transition-[background-color,color] duration-[83ms] ease-linear focus-visible:outline-2 focus-visible:outline-offset-[-2px] focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 ${padSize} ${
              variant === 'accent'
                ? 'aria-selected:bg-[var(--accent)] aria-selected:text-[var(--accent-fg)] text-[var(--text-2)] hover:text-[var(--text-1)]'
                : 'aria-selected:bg-[var(--card-solid)] aria-selected:text-[var(--text-1)] aria-selected:shadow-[var(--shadow-card)] text-[var(--text-2)] hover:bg-[var(--hover)] hover:text-[var(--text-1)]'
            } ${
              orientation === 'horizontal' && variant !== 'accent'
                ? 'after:pointer-events-none after:absolute after:inset-x-2.5 after:bottom-0.5 after:h-0 after:rounded-full after:border-b-[2.5px] after:border-solid after:border-transparent aria-selected:after:border-[var(--accent)]'
                : orientation === 'vertical' && variant !== 'accent'
                  ? 'after:pointer-events-none after:absolute after:top-1/2 after:left-1 after:h-4 after:w-0 after:-translate-y-1/2 after:rounded-full after:border-l-[3px] after:border-solid after:border-transparent aria-selected:after:border-[var(--accent)]'
                  : ''
            }`}
          >
            {o.icon}
            {o.label}
          </button>
        )
      })}
    </div>
  )
}
