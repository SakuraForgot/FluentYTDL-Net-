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
  /** Horizontal only: share the whole width evenly. */
  stretch?: boolean
  className?: string
}

export function AppTabs<T extends string>({
  options,
  value,
  onValueChange,
  orientation = 'horizontal',
  size = 'md',
  stretch = false,
  className = '',
  ...rest
}: AppTabsProps<T>) {
  const skinMaterial = useSkinStore((s) => s.material)

  if (skinMaterial === 'liquid_glass') {
    const highlightClassName = 'bg-white dark:bg-white/18 shadow-xs'
    const selectedText =
      'dark:[&_[role=radio][aria-checked=true]]:!text-white dark:[&_[role=radio][aria-checked=true]]:[[data-glass-traveling]_&]:!text-neutral-300'

    const trackClass = orientation === 'vertical' ? 'bg-transparent!' : `bg-[var(--pill-bg)]! ${stretch ? 'w-full [&_[role=radio]]:flex-1' : ''}`

    return (
      <GlassTabs
        aria-label={rest['aria-label']}
        options={options}
        value={value}
        onValueChange={onValueChange}
        orientation={orientation}
        surface="liquid"
        size={size}
        highlightClassName={highlightClassName}
        className={`${trackClass} ${selectedText} [&_[role=radio]]:text-[14px]! ${className}`}
      />
    )
  }

  const vertical = orientation === 'vertical'
  const padSize = vertical
    ? 'h-10 px-3 text-[14px]'
    : size === 'lg'
      ? 'h-9 px-4 text-[14px]'
      : size === 'sm'
        ? 'h-7 px-3.5 text-[14px]'
        : 'h-[30px] px-4 text-[14px]'
  return (
    <div
      role="tablist"
      aria-orientation={orientation}
      aria-label={rest['aria-label']}
      className={`${
        vertical ? 'flex flex-col items-stretch gap-1' : `${stretch ? 'flex w-full *:flex-1' : 'inline-flex'} items-center rounded-(--radius-control) border border-[var(--stroke)] bg-[var(--segment-track)]`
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
          className={`relative inline-flex cursor-pointer items-center gap-3 rounded-(--radius-control) border border-transparent whitespace-nowrap text-[var(--text-2)] transition-colors duration-[83ms] ease-linear hover:text-[var(--text-1)] focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 aria-selected:text-[var(--text-1)] ${padSize} ${
            vertical
              ? 'justify-start before:absolute before:left-0 before:h-4 before:w-[3px] before:rounded-full hover:bg-[var(--hover)] aria-selected:bg-[var(--hover)] aria-selected:before:bg-[var(--accent)]'
              : '-m-px justify-center after:absolute after:bottom-0 after:h-[3px] after:w-4 after:scale-x-0 after:rounded-full after:bg-[var(--accent)] after:transition-transform after:duration-150 aria-selected:border-[var(--stroke-control)] aria-selected:bg-[var(--segment-thumb)] aria-selected:after:scale-x-100'
          }`}
        >
          {o.icon}
          {o.label}
        </button>
      ))}
    </div>
  )
}
