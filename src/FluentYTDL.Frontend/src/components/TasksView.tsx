import { useEffect, useState } from 'react'
import { GlassCounter } from '@/components/liquid-glass'
import {
  ArrowDown,
  Bug,
  Check,
  CheckCircle2,
  ChevronDown,
  Copy,
  Download,
  FileSearch2,
  FolderOpen,
  ListChecks,
  MoreHorizontal,
  Pause,
  Play,
  RotateCw,
  Search,
  SlidersHorizontal,
  Trash2,
  TriangleAlert,
  X,
  XCircle,
} from 'lucide-react'
import type {
  ExportBugBundleRequest,
  ExportPathResponse,
  PickFileSystemRequest,
  PickFileSystemResponse,
  TaskRecord,
} from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { taskStreamBadge } from '@/presentation/badges'
import { presentDiagnosis, presentRpcError } from '@/presentation/diagnostics'
import { formatClock } from '@/presentation/format'
import {
  isTaskFileMissing,
  presentTaskStatus,
  taskExtensionLabel,
  taskPlanBadges,
  taskPrimaryArtifact,
  taskThumbnailUrl,
} from '@/presentation/tasks'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import {
  computeTaskCounts,
  filterTaskList,
  isTaskActiveStatus,
  useTasksStore,
  type BatchActionKind,
  type TaskFilterGroup,
} from '@/stores/useTasksStore'
import { useWorkbenchStore } from '@/stores/useWorkbenchStore'
import {
  AppButton,
  AppButtonGroup,
  AppButtonGroupItem,
  AppCard,
  AppCheckbox,
  AppDialog,
  AppDropdownMenu,
  AppDropdownMenuContent,
  AppDropdownMenuItem,
  AppDropdownMenuSeparator,
  AppDropdownMenuTrigger,
  AppInfoBar,
  AppInput,
  AppProgressBar,
  AppQualityBadge,
  AppSelect,
  AppTabs,
  AppThumbnail,
  showToast,
  type SelectOption,
} from '@/components/facade'

export function TasksView() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const saveSettings = useAppStore((s) => s.saveSettings)
  const openInspectorForFile = useAppStore((s) => s.openInspectorForFile)
  const navigateTo = useAppStore((s) => s.navigateTo)
  const skinMaterial = useSkinStore((s) => s.material)

  const tasks = useTasksStore((s) => s.tasks)
  const filterGroup = useTasksStore((s) => s.filterGroup)
  const searchQuery = useTasksStore((s) => s.searchQuery)
  const expandedIds = useTasksStore((s) => s.expandedIds)
  const selecting = useTasksStore((s) => s.selecting)
  const selectedIds = useTasksStore((s) => s.selectedIds)
  const pendingRemoveTask = useTasksStore((s) => s.pendingRemoveTask)
  const removeDialogOpen = useTasksStore((s) => s.removeDialogOpen)

  const setFilterGroup = useTasksStore((s) => s.setFilterGroup)
  const setSearchQuery = useTasksStore((s) => s.setSearchQuery)
  const setRemoveDialogOpen = useTasksStore((s) => s.setRemoveDialogOpen)
  const controlTask = useTasksStore((s) => s.controlTask)
  const pauseOrResumeAll = useTasksStore((s) => s.pauseOrResumeAll)
  const retryLowerQuality = useTasksStore((s) => s.retryLowerQuality)
  const executeFixAction = useTasksStore((s) => s.executeFixAction)
  const toggleExpanded = useTasksStore((s) => s.toggleExpanded)
  const toggleSelecting = useTasksStore((s) => s.toggleSelecting)
  const toggleTaskSelected = useTasksStore((s) => s.toggleTaskSelected)
  const toggleSelectAllFiltered = useTasksStore((s) => s.toggleSelectAllFiltered)
  const handleRowSelectClick = useTasksStore((s) => s.handleRowSelectClick)
  const runBatchAction = useTasksStore((s) => s.runBatchAction)
  const requestRemoveTask = useTasksStore((s) => s.requestRemoveTask)
  const confirmRemoveTask = useTasksStore((s) => s.confirmRemoveTask)

  const startReparseFromTask = useWorkbenchStore((s) => s.startReparseFromTask)

  const [rememberChoice, setRememberChoice] = useState(false)
  const [barRendered, setBarRendered] = useState(selecting)
  const [barClosing, setBarClosing] = useState(false)

  useEffect(() => {
    if (selecting) {
      setBarRendered(true)
      setBarClosing(false)
      return
    }
    if (!barRendered) return
    setBarClosing(true)
    const timer = window.setTimeout(() => {
      setBarRendered(false)
      setBarClosing(false)
    }, 190)
    return () => window.clearTimeout(timer)
  }, [selecting, barRendered])

  useEffect(() => {
    if (!selecting) return
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !e.defaultPrevented && !removeDialogOpen) {
        toggleSelecting()
      }
    }
    window.addEventListener('keydown', onKeyDown)
    return () => window.removeEventListener('keydown', onKeyDown)
  }, [selecting, removeDialogOpen, toggleSelecting])

  const counts = computeTaskCounts(tasks)
  const filtered = filterTaskList(tasks, filterGroup, searchQuery)
  const queuedIds = tasks.filter((x) => x.status === 'queued').map((x) => x.id)

  const filterOptions: { value: TaskFilterGroup; label: string }[] = [
    { value: 'all', label: `${t('tasks.groupAll')} (${counts.all})` },
    { value: 'active', label: `${t('tasks.groupActive')} (${counts.active})` },
    { value: 'completed', label: `${t('tasks.groupCompleted')} (${counts.completed})` },
    { value: 'attention', label: `${t('tasks.groupAttention')} (${counts.attention})` },
  ]

  const concurrencyOptions: SelectOption<number>[] = [1, 2, 3, 4].map((n) => ({
    value: n,
    label: String(n),
  }))

  async function updateConcurrency(val: number) {
    if (!settings) return
    try {
      await saveSettings({ ...settings, maxConcurrentDownloads: val })
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    }
  }

  async function copyLink(url: string) {
    try {
      await navigator.clipboard.writeText(url)
      showToast(t('common.copied'), 'success')
    } catch {
      showToast(t('common.copyFailed'), 'info')
    }
  }

  async function exportReport(task: TaskRecord) {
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

  async function handleFix(task: TaskRecord, fixCode: string) {
    try {
      const res = await executeFixAction(task, fixCode)
      if (res === 'retried') {
        if (filterGroup === 'completed' || filterGroup === 'attention') setFilterGroup('all')
        showToast(t('tasks.requeuedToast'), 'success')
      }
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    }
  }

  async function handleBatch(kind: BatchActionKind) {
    try {
      if (kind === 'copy') {
        const urls = tasks.filter((x) => selectedIds.has(x.id)).map((x) => x.url)
        await navigator.clipboard.writeText(urls.join('\n'))
        showToast(t('tasks.batchCopyToast', { count: urls.length }), 'success')
        return
      }
      if (kind === 'folder') {
        const chosen = tasks.filter((x) => selectedIds.has(x.id))
        const hasDiskTarget = chosen.some((x) => Boolean(taskPrimaryArtifact(x)?.existsOnDisk))
        await runBatchAction('folder')
        if (!hasDiskTarget) showToast(t('tasks.fileNotFoundToast'), 'info')
        return
      }
      const { done, skipped } = await runBatchAction(kind)
      if (kind === 'start') showToast(t('tasks.batchSummaryStart', { done, skipped }), 'info')
      else if (kind === 'pause') showToast(t('tasks.batchSummaryPause', { done, skipped }), 'info')
      else if (kind === 'cancel') showToast(t('tasks.batchSummaryCancel', { done, skipped }), 'info')
      else if (kind === 'retry') showToast(t('tasks.batchSummaryRetry', { done, skipped }), 'info')
      else if (kind === 'remove') showToast(t('tasks.batchSummaryRemove', { done }), 'info')
      else if (kind === 'removeFiles') showToast(t('tasks.batchSummaryDeleteFiles', { done }), 'info')
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    }
  }

  const visibleIds = new Set(filtered.map((tItem) => tItem.id))
  let hiddenSelectedCount = 0
  for (const id of selectedIds) {
    if (!visibleIds.has(id)) hiddenSelectedCount += 1
  }
  const allSelected = filtered.length > 0 && filtered.every((tItem) => selectedIds.has(tItem.id))
  const someSelected = !allSelected && filtered.some((tItem) => selectedIds.has(tItem.id))
  const noneSelected = selectedIds.size === 0
  const hasSearch = searchQuery.trim().length > 0
  const canPauseOrResumeAll = counts.anyRunning || counts.anyResumable

  const emptyIcon = hasSearch ? (
    <Search className="size-6 text-[var(--text-2)]" aria-hidden="true" />
  ) : tasks.length === 0 ? (
    <ListChecks className="size-6 text-[var(--text-2)]" aria-hidden="true" />
  ) : filterGroup === 'active' ? (
    <Download className="size-6 text-[var(--text-2)]" aria-hidden="true" />
  ) : (
    <CheckCircle2 className="size-6 text-[var(--text-2)]" aria-hidden="true" />
  )

  const emptyText = hasSearch
    ? t('common.noMatches')
    : tasks.length === 0 || filterGroup === 'all'
      ? t('tasks.emptyAll')
      : filterGroup === 'attention'
        ? t('tasks.emptyAttention')
        : filterGroup === 'completed'
          ? t('tasks.emptyCompleted')
          : t('tasks.emptyActive')

  const showGoDownload = !hasSearch && tasks.length === 0

  return (
    <section className="mx-auto flex w-full max-w-[940px] flex-1 flex-col gap-4 px-2 sm:px-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="flex flex-wrap items-center gap-3">
          <h1 className="text-[24px] font-semibold tracking-tight text-[var(--text-1)]">{t('tasks.title')}</h1>
          <AppTabs<TaskFilterGroup>
            aria-label={t('tasks.groupLabel')}
            options={filterOptions}
            value={filterGroup}
            onValueChange={setFilterGroup}
          />
        </div>

        <div className="flex flex-wrap items-center gap-2.5">
          <AppInput
            size="sm"
            value={searchQuery}
            onChange={setSearchQuery}
            placeholder={t('tasks.searchPlaceholder')}
            label={t('tasks.searchLabel')}
            start={<Search className="size-3.5" />}
            className="w-44"
          />

          <div className="flex items-center gap-2">
            <span className="text-xs leading-none font-medium text-[var(--text-2)]">{t('tasks.concurrency')}</span>
            <AppSelect
              hideLabel
              size="sm"
              align="center"
              label={t('tasks.concurrency')}
              options={concurrencyOptions}
              value={settings?.maxConcurrentDownloads ?? 2}
              onChange={(v) => void updateConcurrency(v)}
              className="w-[64px]! min-w-[64px]! tabular-nums"
            />
          </div>

          <AppButtonGroup aria-label={t('tasks.batchToolbarLabel')} size="sm">
            <AppButtonGroupItem disabled={!canPauseOrResumeAll} onClick={() => void pauseOrResumeAll()}>
              <span className="inline-flex items-center gap-1.5">
                {counts.anyRunning ? <Pause className="size-3.5" /> : <Play className="size-3.5" />}
                <span>{counts.anyRunning ? t('tasks.pauseAll') : t('tasks.resumeAll')}</span>
              </span>
            </AppButtonGroupItem>
            <AppButtonGroupItem disabled={filtered.length === 0 && !selecting} onClick={toggleSelecting}>
              <span className="inline-flex items-center gap-1.5">
                {selecting ? <Check className="size-3.5" /> : <ListChecks className="size-3.5" />}
                <span>{selecting ? t('tasks.finishSelect') : t('tasks.select')}</span>
              </span>
            </AppButtonGroupItem>
          </AppButtonGroup>
        </div>
      </div>

      {filtered.length === 0 ? (
        <div className="flex flex-1 flex-col items-center justify-center gap-3.5 py-12 text-center">
          <div
            className={`grid size-14 place-items-center rounded-2xl border ${
              skinMaterial === 'liquid_glass'
                ? 'border-white/60 bg-white/55 shadow-xs backdrop-blur-md dark:border-white/12 dark:bg-white/8'
                : 'border-[var(--stroke)] bg-[var(--card-alt)]'
            }`}
          >
            {emptyIcon}
          </div>
          <p className="text-sm font-medium text-[var(--text-2)]">{emptyText}</p>
          {showGoDownload && (
            <AppButton variant="accent" size="sm" onClick={() => navigateTo('workbench')}>
              {t('tasks.goDownload')}
            </AppButton>
          )}
        </div>
      ) : (
        <div className="flex flex-col gap-2.5">
          {filtered.map((task) => {
            const running = isTaskActiveStatus(task)
            const paused = task.status === 'paused' || task.status === 'interrupted'
            const attention = task.status === 'failed' || task.status === 'attention_needed'
            const missing = isTaskFileMissing(task)
            const expanded = expandedIds.has(task.id)
            const problem = attention || expanded ? presentDiagnosis(task.diagnosisJson, task.statusDetailCode) : null
            const planBadges = taskPlanBadges(task)
            const streamBadge = taskStreamBadge(task, t)
            const extLabel = taskExtensionLabel(task)
            const queuePos = task.status === 'queued' ? queuedIds.indexOf(task.id) + 1 : 0
            const pct = Math.round(Math.max(0, Math.min(1, task.progressRatio)) * 100)
            const primaryArt = taskPrimaryArtifact(task)
            const hasFile = Boolean(primaryArt?.existsOnDisk)
            const selected = selectedIds.has(task.id)

            return (
              <AppCard
                key={task.id}
                variant="panel"
                onClick={(e) => {
                  if (selecting || e.shiftKey || e.ctrlKey || e.metaKey) {
                    handleRowSelectClick(task, e.shiftKey, e.ctrlKey || e.metaKey)
                  }
                }}
                className={`${skinMaterial === 'liquid_glass' ? 'rounded-2xl! px-4 py-3' : 'px-4 py-3'} transition-colors ${
                  selecting ? 'cursor-pointer' : ''
                } ${selecting && selected ? 'bg-[var(--accent-soft)]/45 ring-2 ring-[var(--accent)]/60' : ''}`}
              >
                <div className="flex flex-wrap items-center gap-3.5 sm:gap-4">
                  {selecting && (
                    <div className="flex shrink-0 items-center" onClick={(e) => e.stopPropagation()}>
                      <AppCheckbox
                        checked={selected}
                        ariaLabel={t('tasks.selectTaskAria', { title: task.title })}
                        onChange={() => toggleTaskSelected(task.id)}
                        size="sm"
                      />
                    </div>
                  )}

                  <div className={missing ? 'shrink-0 opacity-60' : 'shrink-0'}>
                    <AppThumbnail
                      src={taskThumbnailUrl(task)}
                      width={140}
                      duration={task.durationSeconds ? formatClock(task.durationSeconds) : null}
                    />
                  </div>

                  <div className={`min-w-0 flex-1 space-y-1.5 ${missing ? 'opacity-60' : ''}`}>
                    <div className="flex flex-wrap items-center gap-1.5">
                      <span className="truncate text-[14.5px] leading-snug font-semibold text-[var(--text-1)]">{task.title}</span>
                      {extLabel && <AppQualityBadge badge={{ key: 'ext', text: extLabel, tone: 'gray' }} compact />}
                      {planBadges.map((b) => (
                        <AppQualityBadge key={`${b.key}-${b.text}`} badge={b} compact />
                      ))}
                      {streamBadge && <AppQualityBadge badge={streamBadge} compact />}
                    </div>

                    {(running || paused || attention) && (
                      <AppProgressBar
                        value={pct}
                        indeterminate={task.status === 'queued' || task.status === 'extracting'}
                        tone={attention ? 'error' : paused ? 'paused' : 'active'}
                      />
                    )}

                    <div className="flex flex-wrap items-center justify-between gap-2 text-[12.5px] text-[var(--text-2)]">
                      <div className="flex min-w-0 flex-wrap items-center gap-1.5">
                        {task.status === 'completed' && !missing && (
                          <CheckCircle2 className="size-3.5 shrink-0 text-[var(--success)]" aria-hidden="true" />
                        )}
                        {(task.status === 'attention_needed' || missing) && (
                          <TriangleAlert className="size-3.5 shrink-0 text-[var(--caution)]" aria-hidden="true" />
                        )}
                        {task.status === 'failed' && (
                          <XCircle className="size-3.5 shrink-0 text-[var(--critical)]" aria-hidden="true" />
                        )}
                        <span className="truncate">
                          {[task.channelName, presentTaskStatus(task, queuePos)].filter(Boolean).join(' · ')}
                        </span>
                      </div>
                      {(running || paused || attention) && task.status !== 'queued' && task.status !== 'extracting' && (
                        <span className="font-semibold text-[var(--text-1)] tabular-nums">{pct}%</span>
                      )}
                    </div>
                  </div>

                  <div className="flex shrink-0 items-center gap-2" onClick={(e) => e.stopPropagation()}>
                    {running && (
                      <AppButton
                        size="sm"
                        icon={<Pause className="size-3.5" />}
                        onClick={() => void controlTask(task.id, 'pause')}
                      >
                        {t('tasks.actPause')}
                      </AppButton>
                    )}

                    {paused && (
                      <AppButton
                        size="sm"
                        variant="accent"
                        icon={<Play className="size-3.5" />}
                        onClick={() => void controlTask(task.id, 'resume')}
                      >
                        {t('tasks.actResume')}
                      </AppButton>
                    )}

                    {task.status === 'completed' && !missing && hasFile && (
                      <AppButton
                        size="sm"
                        icon={<FolderOpen className="size-3.5" />}
                        onClick={() => void controlTask(task.id, 'open_folder')}
                      >
                        {t('tasks.actOpenFolder')}
                      </AppButton>
                    )}

                    {attention && (
                      <AppButton
                        size="sm"
                        variant="danger"
                        icon={<TriangleAlert className="size-3.5" />}
                        onClick={() => toggleExpanded(task.id)}
                      >
                        {expanded ? t('tasks.actHideProblem') : t('tasks.actShowProblem')}
                      </AppButton>
                    )}

                    <AppDropdownMenu from="top">
                      <AppDropdownMenuTrigger
                        className={skinMaterial === 'liquid_glass' ? 'h-[32px]! w-[32px]! p-0!' : 'h-7! w-7! p-0!'}
                        aria-label={t('tasks.actMore')}
                      >
                        <MoreHorizontal className="size-4" />
                      </AppDropdownMenuTrigger>
                      <AppDropdownMenuContent align="end" className="w-[210px]">
                        <AppDropdownMenuItem disabled={running} onSelect={() => void controlTask(task.id, 'retry')}>
                          <RotateCw className="mr-2 size-3.5" />
                          {task.status === 'completed' || task.status === 'cancelled'
                            ? t('tasks.menuRedownload')
                            : t('tasks.menuRetry')}
                        </AppDropdownMenuItem>
                        {(running || paused) && (
                          <AppDropdownMenuItem onSelect={() => void controlTask(task.id, 'cancel')}>
                            <XCircle className="mr-2 size-3.5" />
                            {t('tasks.menuCancel')}
                          </AppDropdownMenuItem>
                        )}
                        {attention && (
                          <AppDropdownMenuItem onSelect={() => void retryLowerQuality(task)}>
                            <ArrowDown className="mr-2 size-3.5" />
                            {t('tasks.menuLowerQuality')}
                          </AppDropdownMenuItem>
                        )}
                        <AppDropdownMenuItem
                          disabled={selecting && selectedIds.size > 1}
                          onSelect={() => void startReparseFromTask(task)}
                        >
                          <SlidersHorizontal className="mr-2 size-3.5" />
                          {t('tasks.menuReparse')}
                        </AppDropdownMenuItem>
                        {hasFile && primaryArt?.fullPath && (
                          <AppDropdownMenuItem onSelect={() => openInspectorForFile(primaryArt.fullPath)}>
                            <FileSearch2 className="mr-2 size-3.5" />
                            {t('tasks.menuInspect')}
                          </AppDropdownMenuItem>
                        )}
                        <AppDropdownMenuItem onSelect={() => void copyLink(task.url)}>
                          <Copy className="mr-2 size-3.5" />
                          {t('tasks.menuCopyLink')}
                        </AppDropdownMenuItem>
                        {attention && (
                          <AppDropdownMenuItem onSelect={() => void exportReport(task)}>
                            <Bug className="mr-2 size-3.5" />
                            {t('tasks.exportReport')}
                          </AppDropdownMenuItem>
                        )}
                        <AppDropdownMenuSeparator />
                        <AppDropdownMenuItem
                          onSelect={() => {
                            setRememberChoice(false)
                            const outcome = requestRemoveTask(task)
                            if (outcome === 'removed') {
                              showToast(
                                settings?.taskDeletionPolicy === 'delete_files'
                                  ? t('tasks.deletedWithFilesToast')
                                  : t('tasks.removedToast'),
                                'info',
                              )
                            }
                          }}
                        >
                          <Trash2 className="mr-2 size-3.5" />
                          {t('tasks.menuRemoveRecord')}
                        </AppDropdownMenuItem>
                        {!running && !missing && task.artifacts.length > 0 && (
                          <AppDropdownMenuItem
                            destructive
                            onSelect={() => {
                              void controlTask(task.id, 'remove', true).then((res) => {
                                if (res.accepted) showToast(t('tasks.deletedWithFilesToast'), 'info')
                              })
                            }}
                          >
                            <Trash2 className="mr-2 size-3.5" />
                            {t('tasks.menuDeleteWithFiles')}
                          </AppDropdownMenuItem>
                        )}
                      </AppDropdownMenuContent>
                    </AppDropdownMenu>
                  </div>
                </div>

                {expanded && problem && (
                  <div className="mt-3">
                    <AppInfoBar
                      tone="critical"
                      compact
                      title={`${t('tasks.problemLabel')}${problem.what}`}
                      message={`${t('tasks.suggestionLabel')}${problem.how}`}
                      actions={
                        <div className="flex flex-wrap items-center gap-2">
                          {problem.primaryFixCode && problem.primaryFixLabel && (
                            <AppButton size="sm" variant="accent" onClick={() => void handleFix(task, problem.primaryFixCode!)}>
                              {problem.primaryFixLabel}
                            </AppButton>
                          )}
                          {problem.hasSkipAlt && (
                            <AppButton
                              size="sm"
                              onClick={() => void controlTask(task.id, 'remove', false).then(() => showToast(t('tasks.skippedToast'), 'info'))}
                            >
                              {t('tasks.altSkip')}
                            </AppButton>
                          )}
                          <AppButton size="sm" variant="subtle" onClick={() => void exportReport(task)}>
                            {t('tasks.exportReport')}
                          </AppButton>
                        </div>
                      }
                    />
                  </div>
                )}
              </AppCard>
            )
          })}
        </div>
      )}

      {barRendered && (
        <div
          className="tasks-batch-bar sticky bottom-0 z-30 mt-auto pt-2"
          data-state={barClosing ? 'closing' : 'open'}
        >
          <AppCard
            variant="glass"
            blur={14}
            tint={0.86}
            role="toolbar"
            aria-label={t('tasks.batchToolbarLabel')}
            className={`flex flex-wrap items-center justify-between gap-2 px-3.5 py-2.5 shadow-[var(--shadow-flyout)] ${
              skinMaterial === 'liquid_glass' ? 'rounded-2xl!' : 'rounded-[8px]'
            }`}
          >
            <div className="flex min-w-0 flex-1 items-center gap-2.5">
              <span onClick={(e) => e.stopPropagation()} className="flex shrink-0 items-center">
                <AppCheckbox
                  size="sm"
                  checked={allSelected ? true : someSelected ? 'indeterminate' : false}
                  ariaLabel={t('tasks.selectAllGroup')}
                  onChange={() => toggleSelectAllFiltered(filtered)}
                />
              </span>

              {(() => {
                const txt = t('common.selectedCount', { count: selectedIds.size })
                const token = String(selectedIds.size)
                const idx = txt.indexOf(token)
                if (idx < 0 || skinMaterial !== 'liquid_glass') {
                  return <span className="shrink-0 text-[13px] font-semibold text-[var(--text-1)] tabular-nums">{txt}</span>
                }
                return (
                  <span className="inline-flex shrink-0 items-center gap-1 text-[13px] font-semibold text-[var(--text-1)] tabular-nums">
                    <span>{txt.slice(0, idx)}</span>
                    <GlassCounter value={selectedIds.size} follow className="font-semibold text-[var(--text-1)]" />
                    <span>{txt.slice(idx + token.length)}</span>
                  </span>
                )
              })()}

              {hiddenSelectedCount > 0 ? (
                <span className="hidden truncate text-xs text-[var(--text-2)] tabular-nums sm:inline">
                  {t('tasks.batchHiddenCount', { count: hiddenSelectedCount })}
                </span>
              ) : selectedIds.size === 0 ? (
                <span className="hidden truncate text-xs text-[var(--text-2)] md:inline">{t('tasks.batchHint')}</span>
              ) : null}
            </div>

            <div className="flex flex-wrap items-center gap-1.5">
              <AppButton
                size="sm"
                disabled={noneSelected}
                icon={<Play className="size-3.5" />}
                onClick={() => void handleBatch('start')}
              >
                {t('tasks.batchStart')}
              </AppButton>
              <AppButton
                size="sm"
                disabled={noneSelected}
                icon={<Pause className="size-3.5" />}
                onClick={() => void handleBatch('pause')}
              >
                {t('tasks.batchPause')}
              </AppButton>
              <AppButton
                size="sm"
                disabled={noneSelected}
                icon={<X className="size-3.5" />}
                onClick={() => void handleBatch('cancel')}
              >
                {t('tasks.batchCancel')}
              </AppButton>
              <AppButton
                size="sm"
                disabled={noneSelected}
                icon={<RotateCw className="size-3.5" />}
                onClick={() => void handleBatch('retry')}
              >
                {t('tasks.batchRetry')}
              </AppButton>
              <AppButton
                size="sm"
                disabled={noneSelected}
                icon={<Copy className="size-3.5" />}
                onClick={() => void handleBatch('copy')}
              >
                {t('tasks.batchCopy')}
              </AppButton>
              <AppButton
                size="sm"
                disabled={noneSelected}
                icon={<FolderOpen className="size-3.5" />}
                onClick={() => void handleBatch('folder')}
              >
                {t('tasks.batchFolder')}
              </AppButton>

              <AppDropdownMenu from="bottom">
                <AppDropdownMenuTrigger
                  disabled={noneSelected}
                  className={
                    skinMaterial === 'liquid_glass'
                      ? 'h-[32px]! gap-1! px-3! text-[13px]! text-[#d92d20] dark:text-[#ff99a4]'
                      : 'h-7! gap-1! px-2.5! text-xs! text-[#c42b1c] dark:text-[#ff99a4]'
                  }
                >
                  <Trash2 className="size-3.5" />
                  <span>{t('tasks.batchRemove')}</span>
                  <ChevronDown className="size-3 opacity-70" />
                </AppDropdownMenuTrigger>
                <AppDropdownMenuContent side="top" align="end" className="w-[190px]">
                  <AppDropdownMenuItem onSelect={() => void handleBatch('remove')}>
                    <Trash2 className="mr-2 size-3.5" />
                    {t('tasks.batchRemoveRecord')}
                  </AppDropdownMenuItem>
                  <AppDropdownMenuItem destructive onSelect={() => void handleBatch('removeFiles')}>
                    <Trash2 className="mr-2 size-3.5" />
                    {t('tasks.batchRemoveWithFiles')}
                  </AppDropdownMenuItem>
                </AppDropdownMenuContent>
              </AppDropdownMenu>

              <AppButton
                size="sm"
                variant="subtle"
                aria-label={t('tasks.cancelSelect')}
                onClick={toggleSelecting}
                className={skinMaterial === 'liquid_glass' ? 'h-[32px]! w-[32px]! p-0!' : 'h-7! w-7! p-0!'}
              >
                <X className="size-3.5" />
              </AppButton>
            </div>
          </AppCard>
        </div>
      )}

      <AppDialog
        alert
        open={removeDialogOpen}
        onOpenChange={setRemoveDialogOpen}
        title={t('tasks.confirmRemoveTitle')}
        description={pendingRemoveTask?.title}
        footer={
          <div className="flex flex-wrap items-center justify-between gap-3">
            <AppCheckbox
              checked={rememberChoice}
              onChange={setRememberChoice}
              label={t('tasks.rememberChoice')}
              size="sm"
            />
            <div className="flex items-center gap-2">
              <AppButton size="sm" variant="subtle" onClick={() => setRemoveDialogOpen(false)}>
                {t('common.cancel')}
              </AppButton>
              <AppButton size="sm" onClick={() => void confirmRemoveTask(false, rememberChoice)}>
                {t('tasks.removeRecordOnly')}
              </AppButton>
              <AppButton size="sm" variant="danger" onClick={() => void confirmRemoveTask(true, rememberChoice)}>
                {t('tasks.removeWithFilesBtn')}
              </AppButton>
            </div>
          </div>
        }
      />
    </section>
  )
}
