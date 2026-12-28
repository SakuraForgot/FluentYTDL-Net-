// Moves a page into a window of its own, and leads back from there to the task list of the main window.
import { ExternalLink } from 'lucide-react'
import { AppButton, showToast } from '@/components/facade'
import type { ExportPathResponse, OpenDetachedWindowRequest } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { invokeCommand } from '@/services/hostBridge'

function openWindow(route: 'notifications' | 'inspector' | 'tasks'): Promise<void> {
  return invokeCommand<OpenDetachedWindowRequest, ExportPathResponse>('window.open_detached', { route }).then(
    () => undefined,
    (err: unknown) => showToast(presentRpcError(err), 'critical'),
  )
}

export const showTasksInMainWindow = () => openWindow('tasks')

export function OpenDetachedButton({ route, onOpened }: { route: 'notifications' | 'inspector'; onOpened?: () => void }) {
  const { t } = useI18n()
  return (
    <AppButton
      size="sm"
      variant="subtle"
      icon={<ExternalLink className="size-3.5" />}
      onClick={() => void openWindow(route).then(onOpened)}
    >
      {t('common.openDetached')}
    </AppButton>
  )
}
