import type { ReactNode } from 'react'
import { useI18n } from '@/i18n'

/** A titled block of settings: one sheet, one hairline per row. */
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
    <section className="flex flex-col gap-2">
      {(title || actions) && (
        <div className="flex min-h-8 flex-wrap items-center justify-between gap-2 px-1">
          {title && <h2 className="text-[14px] font-semibold text-[var(--text-1)]">{title}</h2>}
          {actions}
        </div>
      )}
      <div className="app-sheet app-rows">{children}</div>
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
    <div className={`px-4 py-3 ${nested ? 'pl-[50px]' : ''} ${className}`}>
      <div className="flex min-h-9 flex-wrap items-center justify-between gap-x-6 gap-y-2">
        <div className="flex min-w-0 flex-1 items-center gap-4">
          {icon && !nested && <span className="shrink-0 text-[var(--text-2)] [&_svg]:size-[18px]">{icon}</span>}
          <div className="min-w-0 flex-1">
            <div className="flex flex-wrap items-center gap-2">
              <span className="text-[14px] text-[var(--text-1)]">{title}</span>
              {saved && <span className="text-[12px] text-[var(--success)]">{t('common.saved')}</span>}
              {error && <span className="text-[12px] text-[var(--critical)]">{error}</span>}
            </div>
            {description && <p className="text-[12px] leading-[18px] text-[var(--text-2)]">{description}</p>}
          </div>
        </div>
        {children && <div className="flex shrink-0 items-center gap-2">{children}</div>}
      </div>
      {below && <div className={`mt-3 ${icon ? 'pl-[34px]' : ''}`}>{below}</div>}
    </div>
  )
}
