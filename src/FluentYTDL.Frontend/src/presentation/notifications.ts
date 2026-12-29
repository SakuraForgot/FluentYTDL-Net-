import type { AppUpdateFailureReason, NotificationRecord } from '../contracts/generated'
import { hasMessage, t, td } from '../i18n'
import { enumLabel, reportUnmapped } from './enums'
import { formatWhen } from './format'

export interface PresentedNotification {
  id: number
  kind: 'ok' | 'warn' | 'info'
  title: string
  body: string
  timeText: string
  actionLabel: string | null
  messageCode: string
  taskId: string | null
  /** The page that says more about it. */
  opens: 'tasks' | 'components' | null
  isRead: boolean
}

export function presentNotification(n: NotificationRecord): PresentedNotification {
  const known = hasMessage(`notify.${n.messageCode}.title`)
  if (!known) reportUnmapped('notification', n.messageCode)

  const aboutAppUpdate = n.messageCode.startsWith('app_update_')
  const parameters = aboutAppUpdate && n.parameters.reason
    ? { ...n.parameters, reason: enumLabel('AppUpdateFailureReason', n.parameters.reason as AppUpdateFailureReason) }
    : n.parameters

  const title = (known ? td(`notify.${n.messageCode}.title`, parameters) : undefined) ?? t('notify._fallback.title')
  const rawBody = known ? td(`notify.${n.messageCode}.body`, parameters) : undefined
  const body = rawBody || n.parameters.title || ''
  const actionLabel = known ? td(`notify.${n.messageCode}.action`, parameters) ?? null : null

  const kind: PresentedNotification['kind'] =
    n.messageCode === 'task_completed'
      ? 'ok'
      : n.severity === 'warning' || n.severity === 'error'
        ? 'warn'
        : 'info'

  return {
    id: n.id,
    kind,
    title,
    body,
    timeText: formatWhen(n.createdAtUtc),
    actionLabel,
    messageCode: n.messageCode,
    taskId: n.parameters.taskId || null,
    opens: aboutAppUpdate ? 'components' : n.parameters.taskId || n.messageCode === 'quality_shelved' ? 'tasks' : null,
    isRead: n.isRead,
  }
}

export function groupNotifications(list: readonly NotificationRecord[]): {
  today: PresentedNotification[]
  earlier: PresentedNotification[]
} {
  const now = new Date()
  const todayStart = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime()
  const today: PresentedNotification[] = []
  const earlier: PresentedNotification[] = []

  for (const item of list) {
    const ts = Date.parse(item.createdAtUtc)
    const mapped = presentNotification(item)
    if (Number.isFinite(ts) && ts >= todayStart) today.push(mapped)
    else earlier.push(mapped)
  }

  return { today, earlier }
}
