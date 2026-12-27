import { createPortal } from 'react-dom'
import { ArrowDown, Bug, Copy, Download, FileSearch2, FolderOpen, RotateCw, SlidersHorizontal, Trash2, XCircle } from 'lucide-react'
import {
  AppDropdownMenu,
  AppDropdownMenuContent,
  AppDropdownMenuItem,
  AppDropdownMenuSeparator,
  AppDropdownMenuTrigger,
} from '@/components/facade'
import { useI18n } from '@/i18n'
import { isShelvedForQuality, isTaskFileMissing, taskPrimaryArtifact } from '@/presentation/tasks'
import { useAppStore } from '@/stores/useAppStore'
import { isTaskActiveStatus, useTasksStore } from '@/stores/useTasksStore'
import { useWorkbenchStore } from '@/stores/useWorkbenchStore'
import { acceptTaskQuality, copyTaskLink, deleteTaskWithFiles, exportTaskReport, removeTaskRecord } from './taskActions'

export interface TaskMenuTarget {
  taskId: string
  /** Viewport box the menu hangs from: the row's button, or a point for a right click. */
  x: number
  y: number
  width: number
  height: number
}

/** The one menu of the task page, shared by every row's "more" button and by right click. */
export function TaskMenu({ target, onClose }: { target: TaskMenuTarget; onClose: () => void }) {
  const { t } = useI18n()
  const task = useTasksStore((s) => s.tasks.find((x) => x.id === target.taskId))
  const manySelected = useTasksStore((s) => s.selecting && s.selectedIds.size > 1)
  const controlTask = useTasksStore((s) => s.controlTask)
  const retryLowerQuality = useTasksStore((s) => s.retryLowerQuality)
  const openInspectorForFile = useAppStore((s) => s.openInspectorForFile)
  const startReparseFromTask = useWorkbenchStore((s) => s.startReparseFromTask)

  if (!task) return null

  const running = isTaskActiveStatus(task)
  const paused = task.status === 'paused' || task.status === 'interrupted'
  const attention = task.status === 'failed' || task.status === 'attention_needed'
  const artifact = taskPrimaryArtifact(task)
  const filePath = artifact?.existsOnDisk ? artifact.fullPath : null
  const icon = 'mr-2.5 size-4 shrink-0'

  // In <body>: the page's enter animation has a transform, which would re-anchor `fixed`.
  return createPortal(
    <AppDropdownMenu
      plain
      open
      onOpenChange={(open) => {
        if (!open) onClose()
      }}
    >
      <AppDropdownMenuTrigger
        aria-hidden="true"
        tabIndex={-1}
        className="pointer-events-none fixed! min-h-0! min-w-0! border-0! p-0! opacity-0"
        style={{ left: target.x, top: target.y, width: target.width, height: target.height }}
      />
      <AppDropdownMenuContent align={target.width > 1 ? 'end' : 'start'} className="w-[212px]">
        {filePath && (
          <AppDropdownMenuItem onSelect={() => void controlTask(task.id, 'open_folder')}>
            <FolderOpen className={icon} />
            {t('tasks.actOpenFolder')}
          </AppDropdownMenuItem>
        )}
        <AppDropdownMenuItem disabled={running} onSelect={() => void controlTask(task.id, 'retry')}>
          <RotateCw className={icon} />
          {task.status === 'completed' || task.status === 'cancelled' ? t('tasks.menuRedownload') : t('tasks.menuRetry')}
        </AppDropdownMenuItem>
        {(running || paused) && (
          <AppDropdownMenuItem onSelect={() => void controlTask(task.id, 'cancel')}>
            <XCircle className={icon} />
            {t('tasks.menuCancel')}
          </AppDropdownMenuItem>
        )}
        {isShelvedForQuality(task) && (
          <AppDropdownMenuItem onSelect={() => void acceptTaskQuality(task)}>
            <Download className={icon} />
            {t('tasks.acceptQuality')}
          </AppDropdownMenuItem>
        )}
        {attention && !isShelvedForQuality(task) && (
          <AppDropdownMenuItem onSelect={() => void retryLowerQuality(task)}>
            <ArrowDown className={icon} />
            {t('tasks.menuLowerQuality')}
          </AppDropdownMenuItem>
        )}
        <AppDropdownMenuItem disabled={manySelected} onSelect={() => void startReparseFromTask(task)}>
          <SlidersHorizontal className={icon} />
          {t('tasks.menuReparse')}
        </AppDropdownMenuItem>
        {filePath && (
          <AppDropdownMenuItem onSelect={() => openInspectorForFile(filePath)}>
            <FileSearch2 className={icon} />
            {t('tasks.menuInspect')}
          </AppDropdownMenuItem>
        )}
        <AppDropdownMenuItem onSelect={() => void copyTaskLink(task.url)}>
          <Copy className={icon} />
          {t('tasks.menuCopyLink')}
        </AppDropdownMenuItem>
        {attention && (
          <AppDropdownMenuItem onSelect={() => void exportTaskReport(task)}>
            <Bug className={icon} />
            {t('tasks.exportReport')}
          </AppDropdownMenuItem>
        )}
        <AppDropdownMenuSeparator />
        <AppDropdownMenuItem onSelect={() => removeTaskRecord(task)}>
          <Trash2 className={icon} />
          {t('tasks.menuRemoveRecord')}
        </AppDropdownMenuItem>
        {!running && !isTaskFileMissing(task) && task.artifacts.length > 0 && (
          <AppDropdownMenuItem destructive onSelect={() => void deleteTaskWithFiles(task)}>
            <Trash2 className={icon} />
            {t('tasks.menuDeleteWithFiles')}
          </AppDropdownMenuItem>
        )}
      </AppDropdownMenuContent>
    </AppDropdownMenu>,
    document.body,
  )
}
