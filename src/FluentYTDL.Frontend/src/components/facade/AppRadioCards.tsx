import type { QualityBadgeSpec } from '@/presentation/badges'
import { AppQualityBadge } from './AppQualityBadge'

export interface RadioCardOption<T extends string | number> {
  value: T
  title: string
  description?: string
  badges?: readonly QualityBadgeSpec[]
  recommendedTag?: string
  aside?: string
  disabled?: boolean
}

/** Single choice from a list: one sheet, one row per option. */
export function AppRadioCards<T extends string | number>({
  value,
  options,
  onChange,
  label,
  className = '',
}: {
  value: T
  options: readonly RadioCardOption<T>[]
  onChange: (value: T) => void
  label: string
  className?: string
}) {
  return (
    <div role="radiogroup" aria-label={label} className={`app-sheet app-rows overflow-hidden ${className}`}>
      {options.map((opt) => {
        const checked = opt.value === value
        return (
          <button
            key={String(opt.value)}
            type="button"
            role="radio"
            aria-checked={checked}
            disabled={opt.disabled}
            onClick={() => onChange(opt.value)}
            className={`group flex min-h-[54px] w-full cursor-pointer items-center gap-3.5 px-4 py-2 text-left transition-colors duration-100 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 ${
              checked ? 'bg-[var(--row-selected)]' : 'hover:bg-[var(--row-hover)]'
            }`}
          >
            <span
              aria-hidden="true"
              className={`grid size-[18px] shrink-0 place-items-center rounded-full border transition-colors duration-150 ${
                checked
                  ? 'border-[var(--accent)] bg-[var(--accent)]'
                  : 'border-[var(--stroke-surface,var(--text-3))] group-hover:border-[var(--text-2)]'
              }`}
            >
              <span
                className={`size-2 rounded-full bg-[var(--accent-fg)] transition-transform duration-150 ease-out ${
                  checked ? 'scale-100' : 'scale-0'
                }`}
              />
            </span>

            <span className="flex min-w-0 flex-1 flex-wrap items-baseline gap-x-3">
              <span className={`text-[14px] text-[var(--text-1)] ${checked ? 'font-semibold' : ''}`}>{opt.title}</span>
              {opt.recommendedTag && <span className="text-[12px] text-[var(--accent-text)]">{opt.recommendedTag}</span>}
              {opt.description && <span className="text-[12px] text-[var(--text-2)]">{opt.description}</span>}
            </span>

            {opt.badges && opt.badges.length > 0 && (
              <span className="flex shrink-0 items-center gap-1.5">
                {opt.badges.map((b) => (
                  <AppQualityBadge key={`${b.key}-${b.text}`} badge={b} compact />
                ))}
              </span>
            )}
            {opt.aside && (
              <span className="min-w-[84px] shrink-0 text-right text-[13px] text-[var(--text-1)] tabular-nums">
                {opt.aside}
              </span>
            )}
          </button>
        )
      })}
    </div>
  )
}
