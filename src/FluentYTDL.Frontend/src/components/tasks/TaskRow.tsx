import { memo } from 'react'
import { FolderOpen, MoreHorizontal, Pause, Play } from 'lucide-react'
import {
  AppButton,
  AppCheckbox,
  AppInfoBar,
  AppProgressBar,
  AppQualityBadge,
  AppThumbnail,
  showToast,
} from '@/components/facade'
import type { TaskRecord } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { taskStreamBadge } from '@/presentation/badges'
import { presentDiagnosis } from '@/presentation/diagnostics'
import { formatClock } from '@/presentation/format'
import {
  isTaskFileMissing,
  presentTaskStatus,
  taskExtensionLabel,
  taskPlanBadges,
  taskPrimaryArtifact,
  taskProgressState,
  taskThumbnailUrl,
} from '@/presentation/tasks'
import { isTaskActiveStatus, useTasksStore } from '@/stores/useTasksStore'
import { applyTaskFix, exportTaskReport } from './taskActions'
import type { TaskMenuTarget } from './TaskMenu'

/** Memoised: a progress push re-renders only the row it belongs to. */
export const TaskRow = memo(function TaskRow({
  task,
  queuePosition,
  expanded,
  selecting,
  selected,
  onOpenMenu,
}: {
  task: TaskRecord
  queuePosition: number
  expanded: boolean
  selecting: boolean
  selected: boolean
  onOpenMenu: (target: TaskMenuTarget) => void
}) {
  const { t } = useI18n()
  const { controlTask, toggleExpanded, toggleTaskSelected, handleRowSelectClick } = useTasksStore.getState()

  const running = isTaskActiveStatus(task)
  const paused = task.status === 'paused' || task.status === 'interrupted'
  const attention = task.status === 'failed' || task.status === 'attention_needed'
  const missing = isTaskFileMissing(task)
  const progress = running || paused ? taskProgressState(task) : null
  const problem = attention && expanded ? presentDiagnosis(task.diagnosisJson, task.statusDetailCode) : null
  const streamBadge = taskStreamBadge(task, t)
  const extLabel = taskExtensionLabel(task)
  const pct = Math.max(0, Math.min(1, task.progressRatio)) * 100

  return (
    <div
      onClick={(e) => {
        if (selecting || e.shiftKey || e.ctrlKey || e.metaKey) {
          handleRowSelectClick(task, e.shiftKey, e.ctrlKey || e.metaKey)
        }
      }}
      onContextMenu={(e) => {
        e.preventDefault()
        onOpenMenu({ taskId: task.id, x: e.clientX, y: e.clientY, width: 1, height: 1 })
      }}
      className={`px-4 py-3 transition-colors duration-100 ${selecting ? 'cursor-pointer' : ''} ${
        selected ? 'bg-[var(--row-selected)]' : 'hover:bg-[var(--row-hover)]'
      }`}
    >
      <div className="flex items-center gap-4">
        {selecting && (
          <div className="flex shrink-0 items-center" onClick={(e) => e.stopPropagation()}>
            <AppCheckbox
              checked={selected}
              ariaLabel={t('tasks.selectTaskAria', { title: task.title })}
              onChange={() => toggleTaskSelected(task.id)}
            />
          </div>
        )}

        <AppThumbnail
          src={taskThumbnailUrl(task)}
          width={112}
          duration={task.durationSeconds ? formatClock(task.durationSeconds) : null}
          className={missing ? 'opacity-50' : ''}
        />

        <div className="min-w-0 flex-1">
          <div className="flex min-w-0 items-center gap-2">
            <span
              title={task.title}
              className={`truncate text-[14px] font-semibold ${missing ? 'text-[var(--text-2)]' : 'text-[var(--text-1)]'}`}
            >
              {task.title}
            </span>
            <span className="flex shrink-0 items-center gap-1">
              {taskPlanBadges(task).map((b) => (
                <AppQualityBadge key={`${b.key}-${b.text}`} badge={b} compact />
              ))}
              {extLabel && <AppQualityBadge badge={{ key: 'ext', text: extLabel, tone: 'gray' }} compact />}
              {streamBadge && <AppQualityBadge badge={streamBadge} compact />}
            </span>
          </div>

          {progress && (
            <AppProgressBar
              value={pct}
              indeterminate={progress === 'indeterminate'}
              tone={paused ? 'paused' : 'active'}
              className="mt-2 mb-1.5"
            />
          )}

          <div
            className={`truncate text-[13px] tabular-nums ${progress ? '' : 'mt-1'} ${
              attention ? 'text-[var(--critical)]' : missing ? 'text-[var(--caution)]' : 'text-[var(--text-2)]'
            }`}
          >
            {presentTaskStatus(task, queuePosition)}
          </div>
          {!progress && task.channelName && (
            <div className="truncate text-[12px] text-[var(--text-3)]">{task.channelName}</div>
          )}
        </div>

        <div className="flex shrink-0 items-center gap-1.5" onClick={(e) => e.stopPropagation()}>
          {running && (
            <AppButton
              size="sm"
              variant="subtle"
              icon={<Pause className="size-3.5" />}
              onClick={() => void controlTask(task.id, 'pause')}
            >
              {t('tasks.actPause')}
            </AppButton>
          )}
          {paused && (
            <AppButton
              size="sm"
              variant="subtle"
              icon={<Play className="size-3.5" />}
              onClick={() => void controlTask(task.id, 'resume')}
            >
              {t('tasks.actResume')}
            </AppButton>
          )}
          {task.status === 'completed' && !missing && taskPrimaryArtifact(task)?.existsOnDisk && (
            <AppButton
              size="sm"
              variant="subtle"
              icon={<FolderOpen className="size-3.5" />}
              onClick={() => void controlTask(task.id, 'open_folder')}
            >
              {t('tasks.actOpenFolder')}
            </AppButton>
          )}
          {attention && (
            <AppButton size="sm" variant="subtle" aria-expanded={expanded} onClick={() => toggleExpanded(task.id)}>
              {expanded ? t('tasks.actHideProblem') : t('tasks.actShowProblem')}
            </AppButton>
          )}
          <AppButton
            size="sm"
            variant="subtle"
            aria-label={t('tasks.actMore')}
            aria-haspopup="menu"
            className="aspect-square px-0!"
            onClick={(e) => {
              const box = e.currentTarget.getBoundingClientRect()
              onOpenMenu({ taskId: task.id, x: box.left, y: box.top, width: box.width, height: box.height })
            }}
          >
            <MoreHorizontal className="size-4" />
          </AppButton>
        </div>
      </div>

      {problem && (
        <div className="mt-3 cursor-default" onClick={(e) => e.stopPropagation()}>
          <AppInfoBar
            tone="critical"
            title={`${t('tasks.problemLabel')}${problem.what}`}
            message={`${t('tasks.suggestionLabel')}${problem.how}`}
            actions={
              <>
                {problem.primaryFixCode && problem.primaryFixLabel && (
                  <AppButton size="sm" variant="accent" onClick={() => void applyTaskFix(task, problem.primaryFixCode!)}>
                    {problem.primaryFixLabel}
                  </AppButton>
                )}
                {problem.hasSkipAlt && (
                  <AppButton
                    size="sm"
                    onClick={() =>
                      void controlTask(task.id, 'remove', false).then(() => showToast(t('tasks.skippedToast'), 'info'))
                    }
                  >
                    {t('tasks.altSkip')}
                  </AppButton>
                )}
                <AppButton size="sm" variant="subtle" onClick={() => void exportTaskReport(task)}>
                  {t('tasks.exportReport')}
                </AppButton>
              </>
            }
          />
        </div>
      )}
    </div>
  )
})
