import type { ReactNode } from 'react'
import { AlertTriangle, CheckCircle2, Info, X, XCircle } from 'lucide-react'
import { useI18n } from '@/i18n'
import { useSkinStore } from '@/stores/useSkinStore'
import { AppButton } from './AppButton'

export type InfoBarTone = 'info' | 'caution' | 'critical' | 'success'

const TONE_MAP: Record<InfoBarTone, { bg: string; iconBg: string; iconColor: string; Icon: typeof Info }> = {
  info: {
    bg: 'bg-[var(--info-bg)] border-[var(--border)]',
    iconBg: 'bg-sky-500/15',
    iconColor: 'text-[var(--accent)]',
    Icon: Info,
  },
  caution: {
    bg: 'bg-[var(--caution-bg)] border-amber-500/25',
    iconBg: 'bg-amber-500/16',
    iconColor: 'text-[var(--caution)]',
    Icon: AlertTriangle,
  },
  critical: {
    bg: 'bg-[var(--critical-bg)] border-rose-500/25',
    iconBg: 'bg-rose-500/16',
    iconColor: 'text-[var(--critical)]',
    Icon: XCircle,
  },
  success: {
    bg: 'bg-[var(--success-bg)] border-emerald-500/25',
    iconBg: 'bg-emerald-500/16',
    iconColor: 'text-[var(--success)]',
    Icon: CheckCircle2,
  },
}

export function AppInfoBar({
  tone = 'info',
  title,
  message,
  compact = false,
  dismissible = false,
  onDismiss,
  actions,
  className = '',
}: {
  tone?: InfoBarTone
  title?: string | null
  message: string
  compact?: boolean
  dismissible?: boolean
  onDismiss?: () => void
  actions?: ReactNode
  className?: string
}) {
  const { t } = useI18n()
  const skinMaterial = useSkinStore((s) => s.material)
  const isGlass = skinMaterial === 'liquid_glass'
  const cfg = TONE_MAP[tone]
  const Icon = cfg.Icon
  const pad = compact ? 'px-3.5 py-2' : 'px-4 py-3'

  const content = (
    <div className={`flex ${compact ? 'items-center' : 'items-start'} gap-3 text-[var(--text-1)]`}>
      <span
        className={`grid size-7 shrink-0 place-items-center rounded-lg ${cfg.iconBg} ${cfg.iconColor}`}
      >
        <Icon className="size-4" />
      </span>
      {compact ? (
        <div className="flex min-w-0 flex-1 flex-wrap items-baseline gap-x-2 gap-y-0.5">
          {title && <span className="shrink-0 text-[13px] font-semibold">{title}</span>}
          <span className="min-w-0 text-[13px] text-[var(--text-2)]">{message}</span>
        </div>
      ) : (
        <div className="min-w-0 flex-1">
          {title && <div className="text-[13px] font-semibold">{title}</div>}
          <div className="text-[13px] text-[var(--text-2)]">{message}</div>
          {actions && <div className="mt-2.5 flex flex-wrap items-center gap-2">{actions}</div>}
        </div>
      )}
      {compact && actions && <div className="ml-auto flex shrink-0 flex-wrap items-center gap-2">{actions}</div>}
      {dismissible && onDismiss &&
        (isGlass ? (
          <AppButton
            size="sm"
            variant="subtle"
            pull={false}
            aria-label={t('common.close')}
            onClick={onDismiss}
            className="size-7! rounded-full! px-0!"
          >
            <X className="size-4" />
          </AppButton>
        ) : (
          <button
            type="button"
            aria-label={t('common.close')}
            onClick={onDismiss}
            className="cursor-pointer rounded-lg p-1 text-[var(--text-3)] hover:bg-[var(--overlay-hover)] hover:text-[var(--text-1)]"
          >
            <X className="size-4" />
          </button>
        ))}
    </div>
  )

  return (
    <div role="status" className={`${isGlass ? 'rounded-2xl' : 'rounded-[4px]'} border ${cfg.bg} ${pad} ${className}`}>
      {content}
    </div>
  )
}
