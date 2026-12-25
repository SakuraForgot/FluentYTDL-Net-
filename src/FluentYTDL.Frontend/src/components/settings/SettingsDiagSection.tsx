import { useState } from 'react'
import { Bug, FolderOpen, Search } from 'lucide-react'
import type {
  ExportBugBundleRequest,
  ExportPathResponse,
  PickFileSystemRequest,
  PickFileSystemResponse,
} from '@/contracts/generated'
import { useI18n } from '@/i18n'
import type { BadgeTone } from '@/presentation/badges'
import { presentDiagnosis, presentRpcError } from '@/presentation/diagnostics'
import { formatTime } from '@/presentation/format'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useTasksStore } from '@/stores/useTasksStore'
import {
  AppButton,
  AppCard,
  AppInput,
  AppQualityBadge,
  AppSettingCard,
  AppTabs,
  showToast,
} from '@/components/facade'
import { useSettingsContext } from './settingsContext'

type LogFilter = 'all' | 'warn' | 'err'

export function SettingsDiagSection() {
  const { t } = useI18n()
  const logs = useAppStore((s) => s.logs)
  const navigateTo = useAppStore((s) => s.navigateTo)
  const tasks = useTasksStore((s) => s.tasks)
  const { savedCard, cardErrors, flashSaved, setCardError, clearCardError } = useSettingsContext()

  const [level, setLevel] = useState<LogFilter>('all')
  const [query, setQuery] = useState('')
  const [exporting, setExporting] = useState(false)

  const errCount = logs.filter((e) => e.level === 'error').length
  const warnAndErrCount = logs.filter((e) => e.level === 'warning' || e.level === 'error').length

  const filteredLogs = [...logs].reverse().filter((entry) => {
    if (level === 'err' && entry.level !== 'error') return false
    if (level === 'warn' && entry.level !== 'warning' && entry.level !== 'error') return false
    const q = query.trim().toLowerCase()
    if (!q) return true
    return (
      entry.message.toLowerCase().includes(q) ||
      entry.category.toLowerCase().includes(q) ||
      (entry.taskId?.toLowerCase().includes(q) ?? false)
    )
  })

  const issues = tasks
    .filter((x) => x.status === 'failed' || x.status === 'attention_needed' || Boolean(x.diagnosisJson))
    .slice(0, 8)
    .map((task) => ({ task, problem: presentDiagnosis(task.diagnosisJson, task.statusDetailCode) }))

  async function exportBundle() {
    setExporting(true)
    clearCardError('export')
    try {
      const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
        mode: 'save_file',
        title: t('settings.diag.exportPickTitle'),
        initialDirectory: null,
        filter: 'ZIP (*.zip)|*.zip',
        defaultFileName: 'fluentytdl-diagnostics.zip',
      })
      if (picked.cancelled || !picked.selectedPath) return
      const res = await invokeCommand<ExportBugBundleRequest, ExportPathResponse>('diagnostics.export_bug_bundle', {
        outputZipPath: picked.selectedPath,
        focusTaskId: null,
      })
      flashSaved('export')
      showToast(t('settings.diag.exportedToast', { path: res.outputPath }), 'success')
    } catch (err) {
      setCardError('export', presentRpcError(err))
    } finally {
      setExporting(false)
    }
  }

  return (
    <div className="flex flex-col gap-6">
      <div className="flex flex-col gap-2.5">
        <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.diag.groupTitle')}</h2>
        <AppSettingCard
          icon={<Bug className="size-4" />}
          title={t('settings.diag.exportTitle')}
          description={t('settings.diag.exportDesc')}
          saved={savedCard === 'export'}
          error={cardErrors.export}
        >
          <AppButton size="sm" variant="accent" disabled={exporting} onClick={() => void exportBundle()}>
            {t('settings.diag.exportBtn')}
          </AppButton>
          <AppButton
            size="sm"
            icon={<FolderOpen className="size-3.5" />}
            onClick={() => void invokeCommand('diagnostics.open_logs_dir')}
          >
            {t('settings.diag.openLogsBtn')}
          </AppButton>
        </AppSettingCard>
      </div>

      <div className="flex flex-col gap-2.5">
        <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.diag.taskErrorsGroup')}</h2>
        {issues.length === 0 ? (
          <AppCard className="p-4 text-xs text-[var(--text-2)]">{t('settings.diag.taskErrorsEmpty')}</AppCard>
        ) : (
          issues.map(({ task, problem }) => (
            <AppCard key={task.id} className="flex flex-wrap items-center justify-between gap-2 p-3.5">
              <div className="min-w-0 flex-1">
                <div className="truncate text-[13.5px] font-medium text-[var(--text-1)]">{task.title}</div>
                <div className="text-xs text-[var(--critical)]">{problem?.what}</div>
              </div>
              <AppButton size="sm" variant="subtle" onClick={() => navigateTo('tasks')}>
                {t('settings.diag.viewInTasksBtn')}
              </AppButton>
            </AppCard>
          ))
        )}
      </div>

      <div className="flex flex-col gap-2.5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.diag.logsGroup')}</h2>
          <div className="flex flex-wrap items-center gap-2">
            <AppTabs<LogFilter>
              aria-label={t('settings.diag.levelFilterLabel')}
              size="sm"
              options={[
                { value: 'all', label: t('settings.diag.levelAllCount', { count: logs.length }) },
                { value: 'warn', label: t('settings.diag.levelWarnCount', { count: warnAndErrCount }) },
                { value: 'err', label: t('settings.diag.levelErrCount', { count: errCount }) },
              ]}
              value={level}
              onValueChange={setLevel}
            />
            <AppInput
              size="sm"
              value={query}
              onChange={setQuery}
              placeholder={t('settings.diag.searchPlaceholder')}
              label={t('settings.diag.searchLabel')}
              start={<Search className="size-3.5" />}
              className="w-48"
            />
          </div>
        </div>

        <AppCard className="p-1">
          <div className="max-h-[340px] divide-y divide-[var(--divider)] overflow-y-auto rounded-xl">
            {filteredLogs.length === 0 ? (
              <div className="p-6 text-center text-xs text-[var(--text-2)]">{t('settings.diag.logsEmpty')}</div>
            ) : (
              filteredLogs.map((entry) => {
                const tone: BadgeTone =
                  entry.level === 'error' ? 'red' : entry.level === 'warning' ? 'orange' : entry.level === 'info' ? 'blue' : 'gray'
                return (
                  <div key={entry.seq} className="flex items-start gap-2.5 px-3 py-2 text-xs">
                    <span className="shrink-0 font-mono text-[11px] text-[var(--text-3)] tabular-nums">
                      {formatTime(entry.timestampUtc)}
                    </span>
                    <AppQualityBadge badge={{ key: 'lvl', text: entry.level.toUpperCase(), tone }} compact />
                    <span className="shrink-0 font-mono text-[11px] text-[var(--text-2)]">[{entry.category}]</span>
                    <span className="min-w-0 flex-1 break-words text-[var(--text-1)]">{entry.message}</span>
                  </div>
                )
              })
            )}
          </div>
        </AppCard>
      </div>
    </div>
  )
}
