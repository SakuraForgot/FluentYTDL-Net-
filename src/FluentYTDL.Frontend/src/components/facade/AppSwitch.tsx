import { Switch as LiquidSwitch } from '@/components/liquid-glass/controls/Switch'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { resolveIsDark } from '@/presentation/theme'

export interface AppSwitchProps {
  checked: boolean
  onChange: (checked: boolean) => void
  label?: string
  description?: string
  size?: 'sm' | 'md' | 'lg'
  disabled?: boolean
}

export function AppSwitch({
  checked,
  onChange,
  label = '',
  description,
  size = 'md',
  disabled = false,
}: AppSwitchProps) {
  const skinMaterial = useSkinStore((s) => s.material)
  const settings = useAppStore((s) => s.settings)
  const sysDark = useAppStore((s) => s.systemPrefersDark)
  const theme = resolveIsDark(settings?.theme ?? 'system', sysDark) ? 'dark' : 'light'

  if (skinMaterial === 'liquid_glass') {
    return (
      <LiquidSwitch
        checked={checked}
        onChange={onChange}
        label={label}
        description={description}
        theme={theme}
        size={size}
        disabled={disabled}
      />
    )
  }

  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      aria-label={label || undefined}
      disabled={disabled}
      onClick={() => onChange(!checked)}
      className="group inline-flex cursor-pointer items-center gap-2 rounded-full focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45"
    >
      <span
        className={`relative inline-flex h-5 w-10 items-center rounded-full border transition-colors duration-[120ms] ease-[cubic-bezier(0,0,0,1)] ${
          checked
            ? 'border-[var(--accent)] bg-[var(--accent)] group-hover:bg-[var(--accent-hover)]'
            : 'border-[var(--stroke-surface)] bg-[var(--control-bg)] group-hover:bg-[var(--hover)]'
        }`}
      >
        <span
          className={`rounded-full transition-[transform,width,height,background-color] duration-[150ms] ease-[cubic-bezier(0,0,0,1)] group-hover:scale-x-[1.15] group-active:scale-x-[1.28] ${
            checked
              ? 'size-3.5 translate-x-[21px] origin-right bg-[var(--accent-fg)]'
              : 'size-3 translate-x-[3px] origin-left bg-[var(--text-2)] group-hover:bg-[var(--text-1)]'
          }`}
        />
      </span>
      {label && <span className="text-[14px] text-[var(--text-1)]">{label}</span>}
    </button>
  )
}
