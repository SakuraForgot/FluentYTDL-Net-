import { useMemo } from 'react'
import { AlertTriangle, Bell, CheckCircle2, Info, XCircle } from 'lucide-react'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { useI18n } from '@/i18n'
import { presentNotification } from '@/presentation/notifications'
import { OpenDetachedButton } from '@/components/shell/OpenDetachedButton'
import {
  AppButton,
  AppPopover,
  AppPopoverClose,
  AppPopoverContent,
  AppPopoverTrigger,
} from '@/components/facade'

export function NotificationItemsList({
  onSelect,
  maxHeightClass = 'max-h-[380px]',
}: {
  /** Told whether the notification is about something in the task list. */
  onSelect?: (aboutTasks: boolean) => void
  maxHeightClass?: string
}) {
  const { t } = useI18n()
  const notifications = useAppStore((s) => s.notifications)
  const dismissedBeforeId = useAppStore((s) => s.dismissedNotifBeforeId)

  const visibleNotifications = useMemo(
    () => notifications.filter((n) => n.id > dismissedBeforeId),
    [notifications, dismissedBeforeId],
  )

  return (
    <div className={`${maxHeightClass} space-y-2 overflow-y-auto pr-0.5`}>
      {visibleNotifications.length === 0 ? (
        <div className="py-8 text-center text-[14px] opacity-65">{t('notifications.empty')}</div>
      ) : (
        visibleNotifications.map((item) => {
          const ui = presentNotification(item)
          const Icon =
            item.severity === 'error'
              ? XCircle
              : item.severity === 'warning'
                ? AlertTriangle
                : item.severity === 'success'
                  ? CheckCircle2
                  : Info
          const iconTone =
            item.severity === 'error'
              ? 'text-rose-500 bg-rose-500/12'
              : item.severity === 'warning'
                ? 'text-amber-500 bg-amber-500/12'
                : item.severity === 'success'
                  ? 'text-emerald-500 bg-emerald-500/12'
                  : 'text-sky-500 bg-sky-500/12'

          return (
            <button
              key={item.id}
              type="button"
              onClick={() => onSelect?.(Boolean(ui.taskId) || ui.messageCode === 'quality_shelved')}
              className="flex w-full cursor-pointer items-start gap-3 app-inset border border-current/10 bg-current/[0.04] p-3 text-left transition-colors hover:bg-current/[0.08]"
            >
              <span className={`grid size-8 shrink-0 place-items-center app-inset ${iconTone}`}>
                <Icon className="size-4" />
              </span>
              <div className="min-w-0 flex-1">
                <div className="flex items-center justify-between gap-2">
                  <span className="truncate text-[14px] font-semibold">{ui.title}</span>
                  <span className="shrink-0 text-[12px] opacity-55 tabular-nums">
                    {ui.timeText}
                  </span>
                </div>
                {ui.body && (
                  <p className="mt-0.5 line-clamp-3 [overflow-wrap:anywhere] text-[12px] opacity-70">
                    {ui.body}
                  </p>
                )}
              </div>
            </button>
          )
        })
      )}
    </div>
  )
}

export function NotificationFlyout() {
  const { t } = useI18n()
  const material = useSkinStore((s) => s.material)
  const notifications = useAppStore((s) => s.notifications)
  const dismissedBeforeId = useAppStore((s) => s.dismissedNotifBeforeId)
  const open = useAppStore((s) => s.notificationDrawerOpen)
  const setOpen = useAppStore((s) => s.setNotificationDrawerOpen)
  const markAllNotificationsRead = useAppStore((s) => s.markAllNotificationsRead)
  const clearNotifications = useAppStore((s) => s.clearNotifications)
  const navigateTo = useAppStore((s) => s.navigateTo)

  const visibleNotifications = useMemo(
    () => notifications.filter((n) => n.id > dismissedBeforeId),
    [notifications, dismissedBeforeId],
  )
  const unreadCount = useMemo(
    () => visibleNotifications.filter((n) => !n.isRead).length,
    [visibleNotifications],
  )

  return (
    <AppPopover open={open} onOpenChange={setOpen} from="top">
      <AppPopoverTrigger
        className={
          material === 'fluent'
            ? 'relative h-8! w-9! border-transparent! bg-transparent! px-0! hover:bg-[var(--hover)]!'
            : 'relative h-[34px]! w-[34px]! items-center! justify-center! p-0!'
        }
        aria-label={t('nav.notifications')}
      >
        <span className="relative inline-flex items-center justify-center">
          <Bell className="size-4" />
          {unreadCount > 0 && (
            <span className="absolute -top-2 -right-2.5 inline-flex h-4 min-w-4 items-center justify-center rounded-full bg-rose-500 px-1 text-[10px] leading-4 font-bold text-white">
              {unreadCount}
            </span>
          )}
        </span>
      </AppPopoverTrigger>

      <AppPopoverContent side="bottom" align="end" over="edge" className="w-[390px] p-4">
        <div className="mb-3 flex items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <span className="text-[14px] font-semibold">{t('notifications.title')}</span>
            {unreadCount > 0 && (
              <span className="rounded-full bg-[var(--accent-soft)] px-2 py-px text-[12px] font-semibold text-[var(--accent-text)]">
                {unreadCount}
              </span>
            )}
          </div>
          <div className="flex items-center gap-1.5">
            <AppButton
              size="sm"
              variant="subtle"
              disabled={unreadCount === 0}
              onClick={() => void markAllNotificationsRead()}
            >
              {t('notifications.markAllRead')}
            </AppButton>
            <AppButton
              size="sm"
              variant="subtle"
              disabled={visibleNotifications.length === 0}
              onClick={() => void clearNotifications()}
            >
              {t('notifications.clearAll')}
            </AppButton>
          </div>
        </div>

        <NotificationItemsList
          onSelect={(aboutTasks) => {
            setOpen(false)
            if (aboutTasks) navigateTo('tasks')
          }}
        />

        <div className="mt-3 flex items-center gap-2 border-t border-current/10 pt-2.5">
          <OpenDetachedButton route="notifications" onOpened={() => setOpen(false)} />
          <AppPopoverClose className="flex-1">{t('common.close')}</AppPopoverClose>
        </div>
      </AppPopoverContent>
    </AppPopover>
  )
}
