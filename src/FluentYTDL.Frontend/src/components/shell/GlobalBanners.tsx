import { useMemo } from 'react'
import { useAppStore } from '@/stores/useAppStore'
import { useQuickDownloadStore } from '@/stores/useQuickDownloadStore'
import { useWorkbenchStore } from '@/stores/useWorkbenchStore'
import { useI18n } from '@/i18n'
import { enumLabel } from '@/presentation/enums'
import { formatRemaining } from '@/presentation/format'
import { AppButton, AppInfoBar } from '@/components/facade'
import { ListSizePrompt } from '@/components/workbench/ListSizePrompt'
import { useClipboardAction } from './useClipboardAction'

export function GlobalBanners() {
  const { t } = useI18n()
  const gatekeeper = useAppStore((s) => s.gatekeeper)
  const rateLimitRemainingSec = useAppStore((s) => s.rateLimitRemainingSec)
  const dismissedForTrip = useAppStore((s) => s.rateLimitDismissedForTrip)
  const resumeGatekeeper = useAppStore((s) => s.resumeGatekeeper)
  const dismissRateLimitBanner = useAppStore((s) => s.dismissRateLimitBanner)
  const tools = useAppStore((s) => s.tools)
  const navigateTo = useAppStore((s) => s.navigateTo)
  const clipboardPrompt = useAppStore((s) => s.clipboardPrompt)
  const dismissClipboardPrompt = useAppStore((s) => s.dismissClipboardPrompt)
  const setPendingExternalUrl = useAppStore((s) => s.setPendingExternalUrl)
  const quickDownload = useQuickDownloadStore((s) => s.run)
  const hasListPrompt = useQuickDownloadStore((s) => s.prompts.length > 0)
  // The download page shows the prompt under its input box; everywhere else it appears here.
  const inputBoxVisible = useWorkbenchStore((s) => s.mode === 'empty')
  const onDownloadPage = useAppStore((s) => s.activeTab === 'workbench')
  const showListPrompt = hasListPrompt && !(onDownloadPage && inputBoxVisible)

  useClipboardAction()

  const showRateLimit = useMemo(() => {
    if (!gatekeeper.pausedByRateLimit) return false
    const key = gatekeeper.trippedAtUtc ?? 'active'
    return dismissedForTrip !== key
  }, [gatekeeper, dismissedForTrip])

  const missingTools = useMemo(
    () => tools.filter((item) => !item.exists && (item.kind === 'yt_dlp' || item.kind === 'ffmpeg')),
    [tools],
  )

  const rateLimitMsg = useMemo(() => {
    if (rateLimitRemainingSec > 0) {
      return t('rateLimit.bodyWithTimer', { time: formatRemaining(rateLimitRemainingSec) })
    }
    return t('rateLimit.bodyPaused')
  }, [rateLimitRemainingSec, t])

  function handleClipboardQuick() {
    if (!clipboardPrompt) return
    dismissClipboardPrompt()
    void quickDownload(clipboardPrompt.urls.join('\n'), 'button')
  }

  function handleClipboardInspect() {
    if (!clipboardPrompt) return
    setPendingExternalUrl(clipboardPrompt.urls.join('\n'))
    dismissClipboardPrompt()
    navigateTo('workbench')
  }

  if (!showRateLimit && missingTools.length === 0 && !clipboardPrompt && !showListPrompt) return null

  return (
    <div className="mx-auto flex w-full max-w-[1120px] flex-col gap-2.5">
      {showRateLimit && (
        <AppInfoBar
          tone="caution"
          title={t('rateLimit.title')}
          message={rateLimitMsg}
          dismissible
          onDismiss={dismissRateLimitBanner}
          actions={
            <AppButton size="sm" variant="accent" onClick={() => void resumeGatekeeper()}>
              {t('rateLimit.tryOne')}
            </AppButton>
          }
        />
      )}

      {missingTools.length > 0 && (
        <AppInfoBar
          tone="critical"
          title={t('toolchainBanner.title')}
          message={t('toolchainBanner.body', {
            tools: missingTools.map((m) => enumLabel('ExternalToolKind', m.kind)).join('、'),
          })}
          actions={
            <AppButton size="sm" variant="accent" onClick={() => navigateTo('settings', 'components')}>
              {t('toolchainBanner.action')}
            </AppButton>
          }
        />
      )}

      {showListPrompt && <ListSizePrompt />}

      {clipboardPrompt && (
        <AppInfoBar
          tone="info"
          title={t('clipboard.foundTitle')}
          message={t('clipboard.foundCount', { count: clipboardPrompt.urls.length })}
          dismissible
          onDismiss={dismissClipboardPrompt}
          actions={
            <>
              <AppButton size="sm" variant="accent" onClick={handleClipboardQuick}>
                {t('clipboard.quickDownload')}
              </AppButton>
              <AppButton size="sm" onClick={handleClipboardInspect}>
                {t('clipboard.analyze')}
              </AppButton>
            </>
          }
        />
      )}
    </div>
  )
}
