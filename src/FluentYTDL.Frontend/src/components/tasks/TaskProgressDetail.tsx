import { Check, ChevronRight } from 'lucide-react'
import type { TaskRecord } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { taskStepViews, taskStreamViews } from '@/presentation/tasks'

const TONE = {
  waiting: 'text-[var(--text-3)]',
  active: 'font-semibold text-[var(--accent-text)]',
  done: 'text-[var(--text-2)]',
} as const

/** Second line of a running task: each stream's own progress, and where the task is on its way to a saved file. */
export function TaskProgressDetail({ task }: { task: TaskRecord }) {
  const { t } = useI18n()
  const streams = taskStreamViews(task)
  const steps = taskStepViews(task)
  if (streams.length === 0 && steps.length === 0) return null

  return (
    <div className="mt-1 flex flex-wrap items-center justify-between gap-x-6 gap-y-0.5 text-[12px] leading-5 tabular-nums">
      {steps.length > 0 && (
        <ol aria-label={t('tasks.stepsAria')} className="flex flex-wrap items-center gap-x-1">
          {steps.map((step, i) => (
            <li
              key={step.key}
              aria-current={step.state === 'active' ? 'step' : undefined}
              className={`flex items-center gap-1 ${TONE[step.state]}`}
            >
              {i > 0 && <ChevronRight aria-hidden className="size-3 text-[var(--text-3)]" />}
              {step.state === 'done' && <Check aria-hidden className="size-3" />}
              {step.label}
            </li>
          ))}
        </ol>
      )}
      {streams.length > 0 && (
        <ul aria-label={t('tasks.streamsAria')} className="flex flex-wrap items-center gap-x-4">
          {streams.map((s) => (
            <li key={s.key} className="flex items-center gap-1.5">
              <span className="text-[var(--text-2)]">{s.label}</span>
              <span className={s.state === 'waiting' ? 'text-[var(--text-3)]' : 'text-[var(--text-1)]'}>{s.value}</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
