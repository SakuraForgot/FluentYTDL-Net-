import type { ReactNode } from 'react'
import { AlertTriangle, CheckCircle2, Info, X, XCircle } from 'lucide-react'
import { GlassCard, type GlassOptics } from '@/components/liquid-glass'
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

const SHARED_GLASS_INFOBAR: GlassOptics = {
  bendMode: 'bezel',
  bendDepth: 0.22,
  refraction: 1.75,
  dispersion: 0.42,
  rimShine: 0.80,
  saturation: 1.6,
  borderWidth: 0.95,
}

const GLASS_TONE_OPTICS: Record<InfoBarTone, GlassOptics> = {
  info: {
    ...SHARED_GLASS_INFOBAR,
    tintColor: '#e0f0ff',
    borderColor: '#007aff',
    borderAlpha: 0.48,
    dark: { tint: 0.62, tintColor: '#0f2642', borderColor: '#38a1ff', borderAlpha: 0.50 },
  },
  caution: {
    ...SHARED_GLASS_INFOBAR,
    tintColor: '#fef3c7',
    borderColor: '#f59e0b',
    borderAlpha: 0.48,
    dark: { tint: 0.62, tintColor: '#33240d', borderColor: '#fbbf24', borderAlpha: 0.48 },
  },
  critical: {
    ...SHARED_GLASS_INFOBAR,
    tintColor: '#ffe4e8',
    borderColor: '#f43f5e',
    borderAlpha: 0.48,
    dark: { tint: 0.62, tintColor: '#36131c', borderColor: '#fb7185', borderAlpha: 0.48 },
  },
  success: {
    ...SHARED_GLASS_INFOBAR,
    tintColor: '#dcfce7',
    borderColor: '#10b981',
    borderAlpha: 0.48,
    dark: { tint: 0.62, tintColor: '#0d2e22', borderColor: '#34d399', borderAlpha: 0.48 },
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
        className={`grid size-7 shrink-0 place-items-center ${
          isGlass
            ? `rounded-lg shadow-[inset_0_1px_0_rgba(255,255,255,0.65)] dark:shadow-[inset_0_1px_0_rgba(255,255,255,0.16)] ${cfg.iconBg} ${cfg.iconColor}`
            : `rounded-lg ${cfg.iconBg} ${cfg.iconColor}`
        }`}
      >
        <Icon className="size-4" />
      </span>
      {compact ? (
        <div className="flex min-w-0 flex-1 flex-wrap items-baseline gap-x-2 gap-y-0.5">
          {title && <span className="shrink-0 text-[13px] font-semibold">{title}</span>}
          <span className="min-w-0 text-[12.5px] text-[var(--text-2)]">{message}</span>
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

  if (isGlass) {
    const radii = compact ? 'rounded-xl' : 'rounded-2xl'
    return (
      <GlassCard
        role="status"
        material="clear"
        blur={7}
        tint={0.74}
        optics={GLASS_TONE_OPTICS[tone]}
        className={`${radii} ${pad} ${className}`}
      >
        {content}
      </GlassCard>
    )
  }

  return (
    <div role="status" className={`rounded-[6px] border ${cfg.bg} ${pad} ${className}`}>
      {content}
    </div>
  )
}
