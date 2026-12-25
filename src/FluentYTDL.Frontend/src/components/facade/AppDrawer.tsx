import { useEffect, useId, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { X } from 'lucide-react'
import { followGlass } from '@/components/liquid-glass'
import { useI18n } from '@/i18n'
import { useSkinStore } from '@/stores/useSkinStore'
import { AppButton } from './AppButton'
import { AppCard } from './AppCard'

type DrawerPhase = 'closed' | 'opening' | 'open' | 'closing'

/**
 * Full-viewport slide-over drawer rendered in a document.body portal below the titlebar.
 * Slides cleanly from the right edge with zero backdrop blur so left-side content stays sharp.
 */
export function AppDrawer({
  open,
  onClose,
  title,
  subtitle,
  children,
  footer,
}: {
  open: boolean
  onClose: () => void
  title: ReactNode
  subtitle?: ReactNode
  children: ReactNode
  footer?: ReactNode
}) {
  const { t } = useI18n()
  const titleId = useId()
  const skinMaterial = useSkinStore((s) => s.material)
  const isGlass = skinMaterial === 'liquid_glass'
  const [prevOpen, setPrevOpen] = useState(open)
  const [phase, setPhase] = useState<DrawerPhase>(open ? 'open' : 'closed')
  const panelRef = useRef<HTMLDivElement>(null)

  if (open !== prevOpen) {
    setPrevOpen(open)
    setPhase(open ? 'opening' : phase === 'closed' ? 'closed' : 'closing')
  }

  useEffect(() => {
    if (phase === 'opening') {
      const reduced = typeof window !== 'undefined' && window.matchMedia('(prefers-reduced-motion: reduce)').matches
      const timer = window.setTimeout(() => {
        setPhase((cur) => (cur === 'opening' ? 'open' : cur))
        if (panelRef.current) followGlass(panelRef.current)
      }, reduced ? 170 : 360)
      return () => window.clearTimeout(timer)
    }

    if (phase === 'closing') {
      const reduced = typeof window !== 'undefined' && window.matchMedia('(prefers-reduced-motion: reduce)').matches
      const timer = window.setTimeout(() => {
        setPhase((cur) => (cur === 'closing' ? 'closed' : cur))
      }, reduced ? 170 : 250)
      return () => window.clearTimeout(timer)
    }

    return undefined
  }, [phase])

  useEffect(() => {
    if (!open) return
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose()
    }
    const prevOverflow = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    window.addEventListener('keydown', onKey)
    return () => {
      document.body.style.overflow = prevOverflow
      window.removeEventListener('keydown', onKey)
    }
  }, [open, onClose])

  if (phase === 'closed' || typeof document === 'undefined') return null

  return createPortal(
    <div className={`fixed inset-x-0 bottom-0 z-[80] flex justify-end overflow-hidden ${isGlass ? 'top-[52px]' : 'top-12'}`}>
      <div
        aria-hidden="true"
        onClick={() => {
          if (phase !== 'closing') onClose()
        }}
        className="absolute inset-0 bg-transparent"
      />
      <div
        ref={panelRef}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        data-state={phase}
        onAnimationEnd={(e) => {
          if (e.target !== e.currentTarget) return
          if (phase === 'opening') {
            setPhase('open')
            if (panelRef.current) followGlass(panelRef.current)
          } else if (phase === 'closing') {
            setPhase('closed')
          }
        }}
        className="app-drawer-panel relative z-10 flex h-full w-[min(468px,calc(100vw-24px))] flex-col p-3"
      >
        <AppCard
          variant="glass"
          blur={14}
          tint={0.88}
          live={isGlass && (phase === 'opening' || phase === 'closing')}
          className={`flex h-full flex-col ${
            isGlass
              ? 'rounded-3xl shadow-[-10px_0_32px_rgba(15,23,42,0.08),0_14px_34px_rgba(15,23,42,0.10)]'
              : 'rounded-[14px] border-[var(--stroke-surface)]/45 bg-[var(--dialog-bg)] shadow-[var(--shadow-dialog)]'
          }`}
        >
          <div className="flex h-full flex-col overflow-hidden rounded-[inherit]">
            <div className="flex items-start justify-between gap-3 border-b border-[var(--stroke-divider,var(--divider))] px-5 py-4">
              <div className="min-w-0 flex-1">
                <div id={titleId} className="truncate text-[16px] font-semibold text-[var(--text-1)]">
                  {title}
                </div>
                {subtitle && <div className="mt-0.5 truncate text-[12px] text-[var(--text-2)]">{subtitle}</div>}
              </div>
              <AppButton
                size="sm"
                variant="subtle"
                pull={false}
                aria-label={t('common.close')}
                onClick={onClose}
                className={isGlass ? 'size-8! rounded-full! px-0!' : 'size-8! rounded-[5px]! px-0!'}
              >
                <X className="size-4" />
              </AppButton>
            </div>
            <div className="min-h-0 flex-1 overflow-y-auto px-5 py-4">{children}</div>
            {footer && (
              <div className="border-t border-[var(--stroke-divider,var(--divider))] px-5 py-3.5">{footer}</div>
            )}
          </div>
        </AppCard>
      </div>
    </div>,
    document.body,
  )
}
