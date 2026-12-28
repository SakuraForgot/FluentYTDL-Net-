import { useDeferredValue, useEffect, useMemo, useState } from 'react'
import { followGlass } from '@/components/liquid-glass'
import { ActionBarSlot, AppButton, AppCard, AppToaster } from '@/components/facade'
import { useI18n } from '@/i18n'
import { sendChromeReady } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { useWorkbenchStore } from '@/stores/useWorkbenchStore'
import { FirstRunWizard } from '@/components/shell/FirstRunWizard'
import { GlobalBanners } from '@/components/shell/GlobalBanners'
import { NotificationItemsList } from '@/components/shell/NotificationFlyout'
import { SignInScrim } from '@/components/shell/SignInScrim'
import { showTasksInMainWindow } from '@/components/shell/OpenDetachedButton'
import { PrimaryNavigation } from '@/components/shell/PrimaryNavigation'
import { StudioBackdrop } from '@/components/shell/StudioBackdrop'
import { TitleBar } from '@/components/shell/TitleBar'
import { InspectorView } from '@/components/InspectorView'
import { SettingsView } from '@/components/SettingsView'
import { TasksView } from '@/components/TasksView'
import { WorkbenchView } from '@/components/workbench/WorkbenchView'

export default function App() {
  const { t } = useI18n()
  const activeTab = useAppStore((s) => s.activeTab)
  const navDir = useAppStore((s) => s.navDir)
  // The navigation answers the click on its own frame; the page behind it is built right after, in slices.
  const stageTab = useDeferredValue(activeTab)
  const stageDir = useDeferredValue(navDir)
  const ready = useAppStore((s) => s.ready)
  const windowRoute = useAppStore((s) => s.windowRoute)
  const notifications = useAppStore((s) => s.notifications)
  const dismissedBeforeId = useAppStore((s) => s.dismissedNotifBeforeId)
  const markAllNotificationsRead = useAppStore((s) => s.markAllNotificationsRead)
  const clearNotifications = useAppStore((s) => s.clearNotifications)
  const material = useSkinStore((s) => s.material)
  const navLayout = useSkinStore((s) => s.navLayout)
  const workbenchMode = useWorkbenchStore((s) => s.mode)

  const [hash, setHash] = useState(() => (typeof window !== 'undefined' ? window.location.hash : ''))

  useEffect(() => {
    const onHash = () => setHash(window.location.hash)
    window.addEventListener('hashchange', onHash)
    void (async () => {
      await useAppStore.getState().bootstrap()
      useSkinStore.getState().syncDom()
      sendChromeReady()
    })()
    return () => window.removeEventListener('hashchange', onHash)
  }, [])

  const detachedRoute = hash.startsWith('#/detached/')
    ? hash.slice('#/detached/'.length)
    : windowRoute === 'notifications' || windowRoute === 'inspector'
      ? windowRoute
      : null

  const isBottomDock = !detachedRoute && material === 'liquid_glass' && navLayout === 'bottom_dock'
  const hasStickyDownloadBar = !detachedRoute && stageTab === 'workbench' && (workbenchMode === 'single' || workbenchMode === 'list')
  const visibleNotifCount = notifications.filter((n) => n.id > dismissedBeforeId).length
  const unreadNotifCount = notifications.filter((n) => n.id > dismissedBeforeId && !n.isRead).length

  const stage = useMemo(() => {
    switch (stageTab) {
      case 'tasks':
        return <TasksView />
      case 'inspector':
        return <InspectorView />
      case 'settings':
        return <SettingsView />
      default:
        return <WorkbenchView />
    }
  }, [stageTab])

  return (
    <div
      data-fluent-shell="true"
      className="relative flex h-screen w-screen flex-col overflow-hidden bg-[var(--stage)] text-[var(--text-1)] select-none"
    >
      <StudioBackdrop />

      <div className="relative z-10 flex min-h-0 flex-1 flex-col">
        <TitleBar
          detached={Boolean(detachedRoute)}
          detachedTitle={
            detachedRoute === 'notifications'
              ? t('notifications.title')
              : detachedRoute === 'inspector'
                ? t('nav.inspect')
                : undefined
          }
        />

        {detachedRoute === 'notifications' ? (
          <main
            className={`min-h-0 flex-1 overflow-y-auto p-5 ${
              material === 'fluent'
                ? 'rounded-tl-(--radius-dialog) border-t border-l border-[var(--stroke)] bg-[var(--surface)]'
                : ''
            }`}
          >
            <div className="mx-auto max-w-[780px] space-y-3">
              <div className="flex items-center justify-between gap-2">
                <h2 className="text-[18px] font-semibold text-[var(--text-1)]">{t('notifications.title')}</h2>
                <div className="flex items-center gap-2">
                  <AppButton
                    size="sm"
                    variant="subtle"
                    disabled={unreadNotifCount === 0}
                    onClick={() => void markAllNotificationsRead()}
                  >
                    {t('notifications.markAllRead')}
                  </AppButton>
                  <AppButton
                    size="sm"
                    variant="subtle"
                    disabled={visibleNotifCount === 0}
                    onClick={() => void clearNotifications()}
                  >
                    {t('notifications.clearAll')}
                  </AppButton>
                </div>
              </div>
              <AppCard className="p-3">
                <NotificationItemsList
                  maxHeightClass="max-h-none"
                  onSelect={(aboutTasks) => {
                    if (aboutTasks) void showTasksInMainWindow()
                  }}
                />
              </AppCard>
            </div>
          </main>
        ) : detachedRoute === 'inspector' ? (
          <main
            className={`min-h-0 flex-1 overflow-y-auto p-5 ${
              material === 'fluent'
                ? 'rounded-tl-(--radius-dialog) border-t border-l border-[var(--stroke)] bg-[var(--surface)]'
                : ''
            }`}
          >
            <div className="mx-auto max-w-[1120px]">
              <InspectorView detached />
            </div>
          </main>
        ) : (
          <div className="flex min-h-0 flex-1 overflow-hidden">
            {!isBottomDock && <PrimaryNavigation />}

            <div
              data-nav={material === 'fluent' ? undefined : isBottomDock ? 'dock' : 'rail'}
              className={`app-stage relative flex min-w-0 flex-1 flex-col ${
                material === 'fluent' ? 'overflow-hidden rounded-tl-(--radius-dialog) border-t border-l border-[var(--stroke)] bg-[var(--surface)]' : ''
              }`}
            >
            <main className="app-main relative min-h-0 flex-1 overflow-y-auto px-6 pt-7 [scrollbar-gutter:stable] lg:px-9">
              <div className="mx-auto flex min-h-full w-full max-w-[1280px] flex-col gap-4">
                <GlobalBanners />

                {!ready ? (
                  <div className="space-y-4 pt-4" aria-busy="true">
                    <div className="h-10 w-56 animate-pulse rounded-xl bg-[var(--muted)]" />
                    <div className="h-44 animate-pulse rounded-3xl bg-[var(--muted)]" />
                  </div>
                ) : (
                  <div
                    key={stageTab}
                    onAnimationEnd={(e) => followGlass(e.currentTarget)}
                    className={`flex min-h-0 flex-1 flex-col ${
                      stageDir === 'backward' ? 'stage-enter-backward' : 'stage-enter-forward'
                    }`}
                  >
                    {stage}
                  </div>
                )}
              </div>
            </main>
            <ActionBarSlot />
            </div>
          </div>
        )}

        {isBottomDock && <PrimaryNavigation />}
      </div>

      {!detachedRoute && <FirstRunWizard />}
      <SignInScrim />

      <AppToaster
        side="bottom"
        align="end"
        offset={isBottomDock ? (hasStickyDownloadBar ? 196 : 88) : hasStickyDownloadBar ? 116 : 20}
        labels={{ less: t('common.collapse'), clear: t('notifications.clearAll') }}
      />
    </div>
  )
}
