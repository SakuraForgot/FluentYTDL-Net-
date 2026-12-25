import type { ReactNode } from 'react'
import { X } from 'lucide-react'
import { GlassInput } from '@/components/liquid-glass/glass-input'
import { useI18n } from '@/i18n'
import { useSkinStore } from '@/stores/useSkinStore'

export interface AppInputProps {
  value: string
  onChange: (value: string) => void
  placeholder?: string
  label: string
  start?: ReactNode
  end?: ReactNode
  size?: 'sm' | 'md' | 'lg'
  disabled?: boolean
  readOnly?: boolean
  type?: 'text' | 'search' | 'url' | 'password'
  className?: string
  onEnter?: () => void
}

export function AppInput({
  value,
  onChange,
  placeholder,
  label,
  start,
  end,
  size = 'md',
  disabled,
  readOnly,
  type = 'text',
  className = '',
  onEnter,
}: AppInputProps) {
  const { t } = useI18n()
  const skinMaterial = useSkinStore((s) => s.material)

  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassInput
        size={size}
        type={type}
        value={value}
        onValueChange={(next) => onChange(next)}
        placeholder={placeholder}
        aria-label={label}
        clearLabel={t('common.close')}
        start={start}
        end={end}
        disabled={disabled}
        readOnly={readOnly}
        onKeyDown={(e) => {
          if (e.key === 'Enter') onEnter?.()
        }}
        className={className}
      />
    )
  }

  const hClass = size === 'lg' ? 'h-10' : size === 'sm' ? 'h-7' : 'h-8'
  return (
    <div
      className={`relative inline-flex items-center gap-2 rounded-[5px] border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] px-2.5 transition-colors duration-[83ms] focus-within:bg-[var(--card-solid)] after:pointer-events-none after:absolute after:inset-x-[1px] after:bottom-[-1px] after:h-[2px] after:origin-center after:scale-x-0 after:rounded-b-[5px] after:bg-[var(--accent)] after:transition-transform after:duration-150 after:ease-[cubic-bezier(0,0,0,1)] focus-within:after:scale-x-100 ${hClass} ${
        /(^|\s)w-/.test(className) ? className : `w-72 max-w-full ${className}`
      }`}
    >
      {start && <span className="shrink-0 text-[var(--text-3)]">{start}</span>}
      <input
        type={type}
        value={value}
        placeholder={placeholder}
        aria-label={label}
        disabled={disabled}
        readOnly={readOnly}
        onChange={(e) => onChange(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === 'Enter') onEnter?.()
        }}
        className="min-w-0 flex-1 bg-transparent text-[13px] text-[var(--text-1)] outline-none placeholder:text-[var(--text-3)]"
      />
      {end}
      {value && !disabled && !readOnly && (
        <button
          type="button"
          aria-label={t('common.close')}
          onClick={() => onChange('')}
          className="cursor-pointer rounded p-0.5 text-[var(--text-3)] hover:bg-[var(--overlay-hover)] hover:text-[var(--text-1)]"
        >
          <X className="size-3.5" />
        </button>
      )}
    </div>
  )
}
