import type { QualityBadgeSpec } from '@/presentation/badges'
import { useSkinStore } from '@/stores/useSkinStore'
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
  const skinMaterial = useSkinStore((s) => s.material)
  const isGlass = skinMaterial === 'liquid_glass'
  const radii = isGlass ? 'rounded-2xl' : 'rounded-[7px]'

  return (
    <div role="radiogroup" aria-label={label} className={`flex flex-col gap-2.5 ${className}`}>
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
            className={`group relative flex w-full cursor-pointer items-center gap-3.5 border px-4 py-3 text-left focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 ${radii} ${
              isGlass
                ? `backdrop-blur-md transition-[background-color,border-color,box-shadow,transform] duration-[220ms] ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-[background-color,border-color] active:scale-[0.996] motion-reduce:active:scale-100 ${
                    checked
                      ? 'border-[#007aff]/60 bg-[#eaf3ff]/92 shadow-[0_6px_18px_rgba(0,122,255,0.13),inset_0_0_0_1px_rgba(0,122,255,0.20)] dark:border-[#3b9bff]/65 dark:bg-[#0a84ff]/[0.18] dark:shadow-[0_6px_18px_rgba(10,132,255,0.22),inset_0_0_0_1px_rgba(59,155,255,0.24)]'
                      : 'border-black/[0.08] bg-white/78 shadow-[0_2px_10px_rgba(15,23,42,0.04),inset_0_1px_0_rgba(255,255,255,0.75)] hover:border-black/[0.14] hover:bg-white/92 dark:border-white/[0.10] dark:bg-white/[0.06] dark:shadow-[inset_0_1px_0_rgba(255,255,255,0.08)] dark:hover:bg-white/[0.10]'
                  }`
                : `transition-[background-color,border-color,padding,box-shadow] duration-[140ms] ease-[cubic-bezier(0,0,0,1)] ${
                    checked
                      ? 'border-[var(--accent)]/60 bg-[var(--accent-soft)] pl-5 shadow-[var(--shadow-card)]'
                      : 'border-[var(--stroke)] bg-[var(--card-solid)] hover:bg-[var(--hover)] active:bg-[var(--pressed)]'
                  }`
            }`}
          >
            {!isGlass && (
              <span
                aria-hidden="true"
                className={`absolute top-3 bottom-3 left-1 w-[3px] origin-center rounded-full border-l-[3px] border-solid border-[var(--accent)] transition-[transform,opacity] duration-[160ms] ease-[cubic-bezier(0,0,0,1)] motion-reduce:transition-opacity ${
                  checked ? 'scale-y-100 opacity-100' : 'scale-y-0 opacity-0'
                }`}
              />
            )}

            <span
              className={`relative z-10 grid shrink-0 place-items-center rounded-full border ${
                isGlass
                  ? `size-[22px] transition-[background-color,border-color,box-shadow,transform] duration-[240ms] ease-[cubic-bezier(0.34,1.56,0.64,1)] motion-reduce:transition-[background-color,border-color] ${
                      checked
                        ? 'scale-100 border-[#007aff] bg-[#007aff] text-white shadow-[0_2px_8px_rgba(0,122,255,0.34),inset_0_1px_0_rgba(255,255,255,0.38)] dark:border-[#0a84ff] dark:bg-[#0a84ff]'
                        : 'scale-90 border-black/22 bg-white/75 text-transparent group-hover:scale-95 group-hover:border-[#007aff]/45 dark:border-white/25 dark:bg-white/[0.06] dark:group-hover:border-[#3b9bff]/55'
                    }`
                  : `size-5 transition-[background-color,border-color,transform] duration-[150ms] ease-[cubic-bezier(0,0,0,1)] ${
                      checked
                        ? 'scale-100 border-[var(--accent)] bg-[var(--accent)]'
                        : 'scale-95 border-[var(--stroke-surface)] bg-[var(--control-bg)] group-hover:border-[var(--text-3)]'
                    }`
              }`}
            >
              {isGlass ? (
                <svg
                  aria-hidden="true"
                  viewBox="0 0 24 24"
                  fill="none"
                  stroke="currentColor"
                  strokeWidth="2.6"
                  strokeLinecap="round"
                  strokeLinejoin="round"
                  className="size-3.5 transition-[opacity,transform] duration-[220ms] ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-opacity"
                  style={{
                    opacity: checked ? 1 : 0,
                    transform: checked ? 'scale(1)' : 'scale(0.5)',
                  }}
                >
                  <path
                    d="M5.5 12.5l4.2 4.2L18.5 7.5"
                    pathLength={1}
                    strokeDasharray={1}
                    strokeDashoffset={checked ? 0 : 1}
                    className="transition-[stroke-dashoffset] duration-[240ms] ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-none"
                  />
                </svg>
              ) : (
                <span
                  aria-hidden="true"
                  className={`size-2 rounded-full bg-[var(--accent-fg)] transition-[transform,opacity] duration-[150ms] ease-[cubic-bezier(0,0,0,1)] motion-reduce:transition-opacity ${
                    checked ? 'scale-100 opacity-100' : 'scale-0 opacity-0'
                  }`}
                />
              )}
            </span>

            <div className="relative z-10 min-w-0 flex-1">
              <div className="flex flex-wrap items-center gap-2">
                <span className="text-[14px] font-medium text-[var(--text-1)]">{opt.title}</span>
                {opt.recommendedTag &&
                  (isGlass ? (
                    <span className="inline-flex h-5 shrink-0 items-center rounded-full border border-white/55 bg-gradient-to-b from-[#3b9bff]/90 to-[#007aff]/95 px-2 text-[11px] leading-none font-medium text-white shadow-[inset_0_1px_0_rgba(255,255,255,0.65),0_1px_4px_rgba(0,122,255,0.28)] dark:border-white/25 dark:from-[#36a1ff]/85 dark:to-[#0a84ff]/90">
                      {opt.recommendedTag}
                    </span>
                  ) : (
                    <span className="rounded-full bg-[var(--accent-soft)] px-2 py-px text-[11px] font-medium text-[var(--accent-text)]">
                      {opt.recommendedTag}
                    </span>
                  ))}
              </div>
              {opt.description && <div className="mt-0.5 text-[12px] text-[var(--text-2)]">{opt.description}</div>}
            </div>
            {(opt.badges?.length || opt.aside) && (
              <div className="relative z-10 ml-auto flex shrink-0 flex-wrap items-center justify-end gap-1.5">
                {opt.badges?.map((b) => (
                  <AppQualityBadge key={`${b.key}-${b.text}`} badge={b} compact />
                ))}
                {opt.aside && (
                  <span className="min-w-[68px] text-right text-[13px] font-medium text-[var(--text-2)] tabular-nums">
                    {opt.aside}
                  </span>
                )}
              </div>
            )}
          </button>
        )
      })}
    </div>
  )
}
