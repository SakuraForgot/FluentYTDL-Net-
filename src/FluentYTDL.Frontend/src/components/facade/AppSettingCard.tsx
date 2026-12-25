import type { ReactNode } from 'react'
import { useI18n } from '@/i18n'
import { useSkinStore } from '@/stores/useSkinStore'
import { AppCard } from './AppCard'

export function AppSettingCard({
  icon,
  title,
  description,
  saved = false,
  error,
  below,
  children,
  className = '',
}: {
  icon?: ReactNode
  title: string
  description?: string
  saved?: boolean
  error?: string | null
  below?: ReactNode
  children?: ReactNode
  className?: string
}) {
  const { t } = useI18n()
  const skinMaterial = useSkinStore((s) => s.material)
  const isGlass = skinMaterial === 'liquid_glass'

  const inner = (
    <>
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="flex min-w-0 flex-1 items-start gap-3.5">
          {icon && (
            <span
              className={`grid shrink-0 place-items-center ${
                isGlass
                  ? 'size-8 rounded-xl border border-white/60 bg-gradient-to-br from-[#007aff]/18 to-[#38bdf8]/10 text-[#007aff] shadow-[inset_0_1px_0_rgba(255,255,255,0.72),0_2px_6px_rgba(0,122,255,0.10)] dark:border-white/15 dark:from-[#0a84ff]/26 dark:to-[#38bdf8]/10 dark:text-[#5cb3ff]'
                  : 'size-9 rounded-[6px] border border-[var(--stroke)] bg-[var(--card-alt)] text-[var(--accent)]'
              }`}
            >
              {icon}
            </span>
          )}
          <div className="min-w-0 flex-1">
            <div className="flex flex-wrap items-center gap-2">
              <span className="text-[14px] font-medium text-[var(--text-1)]">{title}</span>
              {saved && (
                <span className="rounded-full bg-[var(--success-bg)] px-2 py-px text-[11px] font-medium text-[var(--success)]">
                  {t('common.saved')}
                </span>
              )}
              {error && (
                <span className="rounded-full bg-[var(--critical-bg)] px-2 py-px text-[11px] font-medium text-[var(--critical)]">
                  {error}
                </span>
              )}
            </div>
            {description && <p className="mt-0.5 text-[12px] leading-4 text-[var(--text-2)]">{description}</p>}
          </div>
        </div>
        {children && <div className="flex shrink-0 items-center gap-2">{children}</div>}
      </div>
      {below && <div className="mt-3 border-t border-[var(--stroke-divider,var(--divider))] pt-3">{below}</div>}
    </>
  )

  if (isGlass) {
    return (
      <AppCard variant="panel" blur={6} tint={0.74} className={`px-4 py-3.5 ${className}`}>
        {inner}
      </AppCard>
    )
  }

  return (
    <div
      className={`rounded-[7px] border border-[var(--stroke)] bg-[var(--card-solid)] px-4 py-3.5 shadow-[var(--shadow-card)] transition-colors duration-[83ms] ${className}`}
    >
      {inner}
    </div>
  )
}
