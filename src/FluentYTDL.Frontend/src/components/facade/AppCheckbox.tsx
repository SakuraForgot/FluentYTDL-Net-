import { Checkbox as LiquidCheckbox } from '@/components/liquid-glass/controls/Checkbox'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { resolveIsDark } from '@/presentation/theme'
import { Check, Minus } from 'lucide-react'

export interface AppCheckboxProps {
  checked: boolean | 'indeterminate'
  onChange: (checked: boolean) => void
  label?: string
  ariaLabel?: string
  size?: 'sm' | 'md' | 'lg'
  disabled?: boolean
}

export function AppCheckbox({
  checked,
  onChange,
  label = '',
  ariaLabel,
  size = 'md',
  disabled = false,
}: AppCheckboxProps) {
  const skinMaterial = useSkinStore((s) => s.material)
  const settings = useAppStore((s) => s.settings)
  const sysDark = useAppStore((s) => s.systemPrefersDark)
  const theme = resolveIsDark(settings?.theme ?? 'system', sysDark) ? 'dark' : 'light'

  if (skinMaterial === 'liquid_glass') {
    const boxPx = size === 'sm' ? 18 : size === 'lg' ? 28 : 22
    return (
      <span className="relative inline-flex items-start">
        <LiquidCheckbox
          checked={checked === true}
          onChange={onChange}
          label={label}
          theme={theme}
          size={size}
          disabled={disabled}
        />
        {checked === 'indeterminate' && (
          <span
            aria-hidden="true"
            style={{ width: boxPx, height: boxPx }}
            className="pointer-events-none absolute top-0 left-0 grid place-items-center text-[var(--accent)]"
          >
            <Minus className="size-3 stroke-[2.8]" />
          </span>
        )}
      </span>
    )
  }

  return (
    <button
      type="button"
      role="checkbox"
      aria-checked={checked === 'indeterminate' ? 'mixed' : checked}
      aria-label={ariaLabel || label || undefined}
      disabled={disabled}
      onClick={(e) => {
        e.stopPropagation()
        onChange(checked !== true)
      }}
      className="group inline-flex cursor-pointer items-center gap-2 rounded-[4px] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:opacity-45"
    >
      <span
        className={`grid size-[18px] place-items-center rounded-[4px] border transition-colors duration-[83ms] ease-linear ${
          checked
            ? 'border-[var(--accent)] bg-[var(--accent)] text-[var(--accent-fg)] group-hover:bg-[var(--accent-hover)]'
            : 'border-[var(--stroke-surface)] bg-[var(--control-bg)] group-hover:bg-[var(--hover)]'
        }`}
      >
        {checked === 'indeterminate' ? <Minus className="size-3" /> : checked ? <Check className="size-3" /> : null}
      </span>
      {label && <span className="text-[13px] text-[var(--text-1)]">{label}</span>}
    </button>
  )
}
