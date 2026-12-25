import type { ReactNode } from 'react'
import { useI18n } from '@/i18n'

/** A titled block of settings (see .app-card-list for how each skin draws the rows). */
export function AppSettingGroup({
  title,
  actions,
  children,
}: {
  title?: ReactNode
  actions?: ReactNode
  children: ReactNode
}) {
  return (
    <section className="flex flex-col gap-3">
      {(title || actions) && (
        <div className="flex min-h-8 flex-wrap items-center justify-between gap-2 px-1">
          {title && <h2 className="text-[18px] leading-7 font-semibold text-[var(--text-1)]">{title}</h2>}
          {actions}
        </div>
      )}
      <div className="app-card-list">{children}</div>
    </section>
  )
}

/** One settings row. Must sit inside an AppSettingGroup. */
export function AppSettingCard({
  icon,
  title,
  description,
  saved = false,
  error,
  below,
  nested = false,
  children,
  className = '',
}: {
  icon?: ReactNode
  title: string
  description?: string
  saved?: boolean
  error?: string | null
  below?: ReactNode
  /** Depends on the row above it: indented to line up with that row's text. */
  nested?: boolean
  children?: ReactNode
  className?: string
}) {
  const { t } = useI18n()

  return (
    <div className={`px-5 py-3.5 ${nested ? 'app-setting-nested' : ''} ${className}`}>
      <div className="flex min-h-10 flex-wrap items-center justify-between gap-x-8 gap-y-2">
        <div className="flex min-w-0 flex-[1_1_220px] items-center gap-4">
          {icon && !nested && <span className="app-setting-icon shrink-0">{icon}</span>}
          <div className="min-w-0 flex-1">
            <div className="flex flex-wrap items-center gap-2">
              <span className="text-[14px] text-[var(--text-1)]">{title}</span>
              {saved && <span className="text-[12px] text-[var(--success)]">{t('common.saved')}</span>}
              {error && <span className="text-[12px] text-[var(--critical)]">{error}</span>}
            </div>
            {description && <p className="mt-0.5 text-[12px] leading-[19px] text-[var(--text-2)]">{description}</p>}
          </div>
        </div>
        {children && <div className="flex shrink-0 items-center gap-2">{children}</div>}
      </div>
      {below && <div className={`mt-3 ${icon && !nested ? 'app-setting-below' : ''}`}>{below}</div>}
    </div>
  )
}
