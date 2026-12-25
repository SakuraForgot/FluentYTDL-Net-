import { useEffect, useRef } from 'react'
import logoUrl from '@/assets/logo.png'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { useI18n } from '@/i18n'
import { isWebViewHost, sendTitlebarRects } from '@/services/hostBridge'
import { AccountStatusFlyout } from './AccountStatusFlyout'
import { NotificationFlyout } from './NotificationFlyout'

export function TitleBar({ detached = false, detachedTitle }: { detached?: boolean; detachedTitle?: string }) {
  const { t } = useI18n()
  const activeTab = useAppStore((s) => s.activeTab)
  const material = useSkinStore((s) => s.material)
  const inWebView = isWebViewHost()
  const captionSlotRef = useRef<HTMLDivElement | null>(null)

  useEffect(() => {
    const syncCaptionSlot = () => {
      const el = captionSlotRef.current
      if (!el) return
      const r = el.getBoundingClientRect()
      if (r.width <= 0 || r.height <= 0) return
      sendTitlebarRects(window.devicePixelRatio || 1, {
        x: r.left,
        y: r.top,
        width: r.width,
        height: r.height,
      })
    }

    syncCaptionSlot()
    let observer: ResizeObserver | null = null
    if (captionSlotRef.current && typeof ResizeObserver !== 'undefined') {
      observer = new ResizeObserver(syncCaptionSlot)
      observer.observe(captionSlotRef.current)
    }
    window.addEventListener('resize', syncCaptionSlot)
    return () => {
      observer?.disconnect()
      window.removeEventListener('resize', syncCaptionSlot)
    }
  }, [material, inWebView])

  const pageTitle = detached
    ? (detachedTitle ?? t('common.appName'))
    : activeTab === 'tasks'
      ? t('nav.tasks')
      : activeTab === 'inspector'
        ? t('nav.inspect')
        : activeTab === 'settings'
          ? t('nav.settings')
          : t('nav.download')

  return (
    <header
      className={`drag-region relative z-30 flex ${
        material === 'fluent' ? 'h-12' : 'h-[52px]'
      } shrink-0 items-center justify-between gap-4 pr-0 pl-5 select-none`}
    >
      {/* App brand & current active section */}
      <div className="flex min-w-0 items-center gap-3">
        <img src={logoUrl} alt="" className="size-6 shrink-0 object-contain" draggable={false} />
        <div className="flex items-center gap-2.5 truncate">
          <span className="text-[14px] leading-none font-semibold tracking-tight text-[var(--text-1)]">
            {t('common.appName')}
          </span>
          {!detached && (
            <>
              <span aria-hidden="true" className="text-[var(--text-3)] leading-none">/</span>
              <span className="text-[15px] leading-none font-semibold text-[var(--text-1)]">{pageTitle}</span>
            </>
          )}
          {detached && detachedTitle && (
            <>
              <span aria-hidden="true" className="text-[var(--text-3)] leading-none">/</span>
              <span className="text-[14px] leading-none font-medium text-[var(--text-2)]">{detachedTitle}</span>
            </>
          )}
        </div>
      </div>

      {/* Right flyouts and host caption cutout slot */}
      <div className="flex h-full shrink-0 items-center gap-2">
        {!detached && (
          <div className="no-drag flex h-full shrink-0 items-center gap-2">
            <AccountStatusFlyout />
            <NotificationFlyout />
          </div>
        )}

        <div
          ref={captionSlotRef}
          aria-hidden="true"
          className={`pointer-events-none h-full w-[138px] shrink-0 items-center text-[var(--text-2)] ${
            inWebView ? 'flex' : 'hidden sm:flex'
          }`}
        >
          {!inWebView && (
            <>
              <span
                className={
                  material === 'fluent'
                    ? 'grid h-full w-[46px] place-items-center'
                    : 'grid flex-1 place-items-center'
                }
              >
                <svg width="10" height="10" viewBox="0 0 10 10"><path d="M0 5h10" stroke="currentColor" /></svg>
              </span>
              <span
                className={
                  material === 'fluent'
                    ? 'grid h-full w-[46px] place-items-center'
                    : 'grid flex-1 place-items-center'
                }
              >
                <svg width="10" height="10" viewBox="0 0 10 10"><rect x=".5" y=".5" width="9" height="9" rx="1.5" stroke="currentColor" fill="none" /></svg>
              </span>
              <span
                className={
                  material === 'fluent'
                    ? 'grid h-full w-[46px] place-items-center'
                    : 'grid flex-1 place-items-center'
                }
              >
                <svg width="10" height="10" viewBox="0 0 10 10"><path d="M0 0l10 10M10 0 0 10" stroke="currentColor" /></svg>
              </span>
            </>
          )}
        </div>
      </div>
    </header>
  )
}
