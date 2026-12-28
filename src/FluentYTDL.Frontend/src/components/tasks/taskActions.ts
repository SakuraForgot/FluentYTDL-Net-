import type {
  ExportBugBundleRequest,
  ExportPathResponse,
  PickFileSystemRequest,
  PickFileSystemResponse,
  TaskRecord,
} from '@/contracts/generated'
import { showToast } from '@/components/facade'
import { t } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { presentStatusDetail } from '@/presentation/tasks'
import { invokeCommand } from '@/services/hostBridge'
import { copyLinks } from '@/services/ownClipboard'
import { useAppStore } from '@/stores/useAppStore'
import { useTasksStore } from '@/stores/useTasksStore'

export async function copyTaskLink(url: string) {
  try {
    await copyLinks(url)
    showToast(t('common.copied'), 'success')
  } catch {
    showToast(t('common.copyFailed'), 'info')
  }
}

export async function exportTaskReport(task: TaskRecord) {
  try {
    const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
      mode: 'save_file',
      title: t('tasks.exportReportTitle'),
      initialDirectory: null,
      filter: 'ZIP (*.zip)|*.zip',
      defaultFileName: `fluentytdl_report_${task.id}.zip`,
    })
    if (picked.cancelled || !picked.selectedPath) return
    const res = await invokeCommand<ExportBugBundleRequest, ExportPathResponse>('diagnostics.export_bug_bundle', {
      outputZipPath: picked.selectedPath,
      focusTaskId: task.id,
    })
    showToast(t('tasks.exportSavedToast', { path: res.outputPath }), 'success')
  } catch (err) {
    showToast(presentRpcError(err), 'critical')
  }
}

export async function applyTaskFix(task: TaskRecord, fixCode: string) {
  const store = useTasksStore.getState()
  try {
    const res = await store.executeFixAction(task, fixCode)
    if (res === 'retried') {
      if (store.filterGroup === 'completed' || store.filterGroup === 'attention') store.setFilterGroup('all')
      showToast(t('tasks.requeuedToast'), 'success')
    }
  } catch (err) {
    showToast(presentRpcError(err), 'critical')
  }
}

export async function retryTask(task: TaskRecord) {
  const res = await useTasksStore.getState().controlTask(task.id, 'retry')
  // A finished task keeps looking finished, so the reason has to be told here.
  const reason = res.accepted ? null : presentStatusDetail(res.errorMessage)
  if (reason) showToast(reason, 'info')
}

export async function acceptTaskQuality(task: TaskRecord) {
  const res = await useTasksStore.getState().controlTask(task.id, 'accept_quality')
  if (res.accepted) showToast(t('tasks.requeuedToast'), 'success')
}

export function removeTaskRecord(task: TaskRecord) {
  if (useTasksStore.getState().requestRemoveTask(task) !== 'removed') return
  const withFiles = useAppStore.getState().settings?.taskDeletionPolicy === 'delete_files'
  showToast(withFiles ? t('tasks.deletedWithFilesToast') : t('tasks.removedToast'), 'info')
}

export async function deleteTaskWithFiles(task: TaskRecord) {
  const res = await useTasksStore.getState().controlTask(task.id, 'remove', true)
  if (res.accepted) showToast(t('tasks.deletedWithFilesToast'), 'info')
}
