import { Select as SelectRoot, SelectContent, SelectItem, SelectLabel, SelectList, SelectTrigger, SelectValue } from '@ui-sdk/react/select'
import { ChevronDown } from 'lucide-react'
import { GlassSelect } from '@/components/liquid-glass/glass-select'
import { useSkinStore } from '@/stores/useSkinStore'

export interface SelectOption<T extends string | number> {
  value: T
  label: string
  disabled?: boolean
}

export interface AppSelectProps<T extends string | number> {
  value: T
  options: readonly SelectOption<T>[]
  onChange: (value: T) => void
  label: string
  /** Set true inside compact rows / toolbars / SettingCards where label is already rendered externally. */
  hideLabel?: boolean
  size?: 'sm' | 'md'
  /** Horizontal alignment of the selected label and popup options (use 'center' for compact numeric dropdowns). */
  align?: 'left' | 'center'
  placeholder?: string
  disabled?: boolean
  className?: string
}

export function AppSelect<T extends string | number>({
  value,
  options,
  onChange,
  label,
  hideLabel = false,
  size = 'md',
  align = 'left',
  placeholder,
  disabled,
  className = '',
}: AppSelectProps<T>) {
  const skinMaterial = useSkinStore((s) => s.material)
  const tempo = useSkinStore((s) => s.tempo)

  if (skinMaterial === 'liquid_glass') {
    const stringOptions = options.map((o) => ({
      value: String(o.value),
      label:
        align === 'center' ? (
          <span data-select-centered="" className="w-full text-center tabular-nums">
            {o.label}
          </span>
        ) : (
          o.label
        ),
      disabled: o.disabled,
    }))
    const hasCustomWidth = /(^|\s)!?(?:w-|min-w-)/.test(className)
    const sizeClasses =
      size === 'sm'
        ? `[&_[data-glass-host]]:h-[32px]! [&_[data-glass-host]]:gap-1.5! ${
            align === 'center' ? '[&_[data-glass-host]]:px-2.5!' : '[&_[data-glass-host]]:px-3!'
          } [&_[data-glass-host]]:text-[13px]! [&_[data-glass-host]]:leading-none! [&_[data-glass-host]_svg]:size-3.5!`
        : `[&_[data-glass-host]]:h-[36px]! [&_[data-glass-host]]:gap-2! ${
            align === 'center' ? '[&_[data-glass-host]]:px-3!' : '[&_[data-glass-host]]:px-3.5!'
          } [&_[data-glass-host]]:text-[14px]! [&_[data-glass-host]]:leading-none! [&_[data-glass-host]_svg]:size-4!`
    const alignClass =
      align === 'center'
        ? '[&_[data-glass-host]]:justify-center!'
        : '[&_[data-glass-host]]:justify-between!'
    const glassSelectClass = [
      '[--glass-tint:#ffffff] dark:[--glass-tint:#2a3142]',
      hasCustomWidth ? '' : 'w-auto! min-w-[144px]',
      hideLabel ? 'gap-0! [&>:first-child]:sr-only [&>:first-child]:m-0' : 'gap-1.5!',
      sizeClasses,
      alignClass,
      '[&_[data-glass-host]]:items-center! [&_[data-glass-host]]:py-0! [&_[data-glass-host]>span]:inline-flex [&_[data-glass-host]>span]:items-center [&_[data-glass-host]>span]:leading-none',
    ]
      .filter(Boolean)
      .join(' ')

    return (
      <GlassSelect
        label={label}
        options={stringOptions}
        value={String(value)}
        placeholder={placeholder}
        disabled={disabled}
        tempo={tempo}
        className={`${glassSelectClass} ${className}`}
        onValueChange={(nextStr) => {
          if (nextStr === null) return
          const matched = options.find((o) => String(o.value) === nextStr)
          if (matched && matched.value !== value) onChange(matched.value)
        }}
      />
    )
  }

  return (
    <FluentSelect
      value={value}
      options={options}
      onChange={onChange}
      label={label}
      hideLabel={hideLabel}
      size={size}
      align={align}
      placeholder={placeholder}
      disabled={disabled}
      className={className}
    />
  )
}

function FluentSelect<T extends string | number>({
  value,
  options,
  onChange,
  label,
  hideLabel,
  size = 'md',
  align = 'left',
  placeholder,
  disabled,
  className = '',
}: AppSelectProps<T>) {
  const centered = align === 'center'
  return (
    <SelectRoot
      value={String(value)}
      placeholder={placeholder}
      disabled={disabled}
      onValueChange={(next: unknown) => {
        const matched = options.find((o) => String(o.value) === next)
        if (matched && matched.value !== value) onChange(matched.value)
      }}
    >
      <div className={`flex flex-col gap-1.5 ${/(^|\s)w-/.test(className) ? className : `w-52 ${className}`}`}>
        <SelectLabel className={hideLabel ? 'sr-only' : 'text-[12px] text-[var(--text-2)]'}>{label}</SelectLabel>
        <SelectTrigger
          className={`flex w-full cursor-pointer items-center justify-between gap-2 rounded-[4px] border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] text-[14px] text-[var(--text-1)] outline-none transition-colors duration-[83ms] ease-linear hover:bg-[var(--control-hover)] active:bg-[var(--control-pressed)] focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 ${
            size === 'sm' ? 'h-[30px] px-2.5 text-[13px]' : 'h-8 px-3'
          }`}
        >
          <SelectValue className="min-w-0 truncate" />
          <ChevronDown className="size-3.5 shrink-0 text-[var(--text-2)]" aria-hidden="true" />
        </SelectTrigger>
      </div>
      <SelectContent
        sideOffset={4}
        className="fluent-flyout-in z-[90] min-w-[var(--anchor-width)] rounded-[8px] border border-[var(--stroke)] bg-[var(--flyout-bg)] p-1 text-[var(--text-1)] shadow-[var(--shadow-flyout)] outline-none"
      >
        <SelectList className="max-h-72 overflow-y-auto outline-none">
          {options.map((o) => (
            <SelectItem
              key={String(o.value)}
              value={String(o.value)}
              disabled={o.disabled}
              className={`relative flex h-8 cursor-pointer items-center rounded-[4px] text-[14px] outline-none select-none before:absolute before:left-0 before:h-4 before:w-[3px] before:rounded-full data-[highlighted]:bg-[var(--hover)] data-[selected]:bg-[var(--hover)] data-[selected]:before:bg-[var(--accent)] data-[disabled]:cursor-not-allowed data-[disabled]:opacity-40 ${
                centered ? 'justify-center px-3 tabular-nums' : 'pr-4 pl-3'
              }`}
            >
              <span className="truncate">{o.label}</span>
            </SelectItem>
          ))}
        </SelectList>
      </SelectContent>
    </SelectRoot>
  )
}
