import { useSkinStore } from '@/stores/useSkinStore'
import { Check, Minus } from 'lucide-react'

export interface AppCheckboxProps {
  checked: boolean | 'indeterminate'
  onChange: (checked: boolean) => void
  label?: string
  ariaLabel?: string
  disabled?: boolean
}

export function AppCheckbox({
  checked,
  onChange,
  label = '',
  ariaLabel,
  disabled = false,
}: AppCheckboxProps) {
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')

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
      className="group inline-flex cursor-pointer items-center gap-2 rounded-(--radius-item) focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:opacity-45"
    >
      <span
        className={`grid size-[18px] place-items-center border transition-colors duration-[83ms] ease-linear ${isGlass ? 'rounded-[6px]' : 'rounded-[5px]'} ${
          checked
            ? 'border-[var(--accent)] bg-[var(--accent)] text-[var(--accent-fg)]'
            : 'border-[var(--stroke-surface,var(--text-3))] bg-[var(--control-bg,var(--pill-bg))] group-hover:bg-[var(--hover)]'
        }`}
      >
        {checked === 'indeterminate' ? <Minus className="size-3" /> : checked ? <Check className="size-3" /> : null}
      </span>
      {label && <span className="text-[14px] text-[var(--text-1)]">{label}</span>}
    </button>
  )
}
