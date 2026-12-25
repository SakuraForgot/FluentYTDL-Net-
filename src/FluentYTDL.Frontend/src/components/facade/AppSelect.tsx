import { useEffect, useRef, useState } from 'react'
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
          } [&_[data-glass-host]]:text-[13.5px]! [&_[data-glass-host]]:leading-none! [&_[data-glass-host]_svg]:size-4!`
    const alignClass =
      align === 'center'
        ? '[&_[data-glass-host]]:justify-center!'
        : '[&_[data-glass-host]]:justify-between!'
    const glassSelectClass = [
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
    <FluentSelectFallback
      value={value}
      options={options}
      onChange={onChange}
      label={label}
      hideLabel={hideLabel}
      size={size}
      align={align}
      disabled={disabled}
      className={className}
    />
  )
}

function FluentSelectFallback<T extends string | number>({
  value,
  options,
  onChange,
  label,
  hideLabel,
  size = 'md',
  align = 'left',
  disabled,
  className = '',
}: {
  value: T
  options: readonly SelectOption<T>[]
  onChange: (value: T) => void
  label: string
  hideLabel?: boolean
  size?: 'sm' | 'md'
  align?: 'left' | 'center'
  disabled?: boolean
  className?: string
}) {
  const [open, setOpen] = useState(false)
  const wrapRef = useRef<HTMLDivElement>(null)
  const current = options.find((o) => o.value === value)

  useEffect(() => {
    if (!open) return
    const onDocDown = (e: MouseEvent) => {
      if (wrapRef.current && !wrapRef.current.contains(e.target as Node)) setOpen(false)
    }
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setOpen(false)
    }
    document.addEventListener('mousedown', onDocDown)
    document.addEventListener('keydown', onKey)
    return () => {
      document.removeEventListener('mousedown', onDocDown)
      document.removeEventListener('keydown', onKey)
    }
  }, [open])

  return (
    <div ref={wrapRef} className={`relative flex flex-col gap-1.5 ${/(^|\s)w-/.test(className) ? className : `w-56 ${className}`}`}>
      {!hideLabel && <span className="text-xs font-medium text-[var(--text-2)]">{label}</span>}
      <button
        type="button"
        disabled={disabled}
        aria-label={label}
        aria-expanded={open}
        onClick={() => setOpen((v) => !v)}
        className={`flex w-full cursor-pointer items-center rounded-[5px] border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] font-medium text-[var(--text-1)] transition-colors duration-[83ms] ease-linear hover:bg-[var(--control-hover)] active:bg-[var(--control-pressed)] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:opacity-45 ${
          align === 'center' ? 'justify-center gap-1.5' : 'justify-between gap-2'
        } ${
          size === 'sm'
            ? align === 'center'
              ? 'h-7 px-2 text-xs'
              : 'h-7 px-2.5 text-xs'
            : align === 'center'
              ? 'h-8 px-2.5 text-[13px]'
              : 'h-8 px-3 text-[13px]'
        }`}
      >
        <span className="truncate">{current?.label ?? ''}</span>
        <ChevronDown className={`size-3.5 text-[var(--text-2)] transition-transform duration-150 ease-[cubic-bezier(0,0,0,1)] ${open ? 'rotate-180' : ''}`} />
      </button>
      {open && (
        <div
          role="listbox"
          aria-label={label}
          className="fluent-flyout-in absolute top-full right-0 left-0 z-50 mt-1 max-h-64 overflow-y-auto rounded-[7px] border border-[var(--stroke)] bg-[var(--flyout-bg)] p-1 shadow-[var(--shadow-flyout)]"
        >
          {options.map((o) => {
            const active = o.value === value
            return (
              <button
                key={String(o.value)}
                type="button"
                role="option"
                aria-selected={active}
                disabled={o.disabled}
                onClick={() => {
                  onChange(o.value)
                  setOpen(false)
                }}
                className={`relative flex h-8 w-full cursor-pointer items-center rounded-[5px] text-[13px] font-medium transition-colors duration-[83ms] hover:bg-[var(--hover)] focus-visible:outline-2 focus-visible:outline-offset-[-2px] focus-visible:outline-[var(--accent)] disabled:opacity-40 ${
                  align === 'center' ? 'justify-center px-2 text-center' : 'pr-3 pl-4 text-left'
                } ${
                  active ? 'bg-[var(--hover)] text-[var(--text-1)]' : 'text-[var(--text-1)]'
                }`}
              >
                {active && (
                  <span
                    aria-hidden="true"
                    className="absolute top-2 bottom-2 left-1 w-[3px] rounded-full border-l-[3px] border-solid border-[var(--accent)]"
                  />
                )}
                <span className="truncate">{o.label}</span>
              </button>
            )
          })}
        </div>
      )}
    </div>
  )
}
