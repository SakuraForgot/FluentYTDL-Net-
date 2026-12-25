import type { ReactNode } from 'react'
import { X } from 'lucide-react'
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

const FLUENT_FRAME =
  'rounded-[4px] border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] px-2.5 transition-colors duration-[83ms] focus-within:bg-[var(--card-solid)] after:pointer-events-none after:absolute after:inset-x-[1px] after:bottom-[-1px] after:h-[2px] after:origin-center after:scale-x-0 after:rounded-b-[4px] after:bg-[var(--accent)] after:transition-transform after:duration-150 after:ease-[cubic-bezier(0,0,0,1)] focus-within:after:scale-x-100'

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
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')

  const hClass = isGlass
    ? size === 'lg' ? 'h-11' : size === 'sm' ? 'h-8' : 'h-9'
    : size === 'lg' ? 'h-10' : size === 'sm' ? 'h-[30px]' : 'h-8'
  const frameClass = isGlass
    ? 'rounded-full border border-[var(--pill-border)] bg-[var(--pill-bg)] px-3.5 shadow-[var(--pill-shadow)] transition-[border-color,box-shadow] duration-150 focus-within:border-[var(--accent)] focus-within:shadow-[0_0_0_3px_var(--accent-soft)]'
    : FLUENT_FRAME
  return (
    <div
      className={`relative inline-flex items-center gap-2 ${frameClass} ${hClass} ${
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
        className="min-w-0 flex-1 bg-transparent text-[14px] text-[var(--text-1)] outline-none placeholder:text-[var(--text-3)]"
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
