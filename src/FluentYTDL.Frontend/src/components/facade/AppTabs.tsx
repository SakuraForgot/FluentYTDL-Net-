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
  className?: string
}

export function AppTabs<T extends string>({
  options,
  value,
  onValueChange,
  orientation = 'horizontal',
  size = 'md',
  className = '',
  ...rest
}: AppTabsProps<T>) {
  const skinMaterial = useSkinStore((s) => s.material)

  if (skinMaterial === 'liquid_glass') {
    const highlightClassName = 'bg-white dark:bg-white/18 shadow-xs'
    const selectedText =
      'dark:[&_[role=radio][aria-checked=true]]:!text-white dark:[&_[role=radio][aria-checked=true]]:[[data-glass-traveling]_&]:!text-neutral-300'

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
        className={`${trackClass} ${selectedText} [&_[role=radio]]:text-[13px]! ${className}`}
      />
    )
  }

  const vertical = orientation === 'vertical'
  const padSize = vertical
    ? 'h-9 px-3 text-[14px]'
    : size === 'lg'
      ? 'h-9 px-4 text-[14px]'
      : size === 'sm'
        ? 'h-[26px] px-3 text-[13px]'
        : 'h-7 px-3.5 text-[14px]'
  return (
    <div
      role="tablist"
      aria-orientation={orientation}
      aria-label={rest['aria-label']}
      className={`${
        vertical ? 'flex flex-col items-stretch gap-1' : 'inline-flex items-center gap-0.5 rounded-[6px] bg-[var(--segment-track)] p-[2px]'
      } ${className}`}
    >
      {options.map((o) => (
        <button
          key={o.value}
          type="button"
          role="tab"
          aria-selected={o.value === value}
          disabled={o.disabled}
          onClick={() => onValueChange(o.value)}
          className={`relative inline-flex cursor-pointer items-center gap-3 rounded-[4px] border border-transparent whitespace-nowrap text-[var(--text-2)] transition-colors duration-[83ms] ease-linear hover:text-[var(--text-1)] focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 aria-selected:text-[var(--text-1)] ${padSize} ${
            vertical
              ? 'justify-start before:absolute before:left-0 before:h-4 before:w-[3px] before:rounded-full hover:bg-[var(--hover)] aria-selected:bg-[var(--hover)] aria-selected:before:bg-[var(--accent)]'
              : 'justify-center aria-selected:border-[var(--stroke)] aria-selected:bg-[var(--segment-thumb)]'
          }`}
        >
          {o.icon}
          {o.label}
        </button>
      ))}
    </div>
  )
}
