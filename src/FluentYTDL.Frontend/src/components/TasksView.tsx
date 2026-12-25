import { useCallback, useEffect, useMemo, useState } from 'react'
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
  ActionBar,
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
  VirtualRows,
  showToast,
  type SelectOption,
} from '@/components/facade'
import { TaskMenu, type TaskMenuTarget } from './tasks/TaskMenu'
import { TaskRow } from './tasks/TaskRow'

const taskKey = (task: TaskRecord) => task.id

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
  const [menuTarget, setMenuTarget] = useState<TaskMenuTarget | null>(null)
  const closeMenu = useCallback(() => setMenuTarget(null), [])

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
  // The engine starts the oldest queued task first; the list shows newest first.
  const queuePositions = useMemo(() => {
    const queued = tasks.filter((x) => x.status === 'queued').reverse()
    return new Map(queued.map((x, i) => [x.id, i + 1]))
  }, [tasks])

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
    <section className="mx-auto flex w-full max-w-[1040px] flex-1 flex-col gap-4">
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
            <span className="text-[12px] leading-none font-medium text-[var(--text-2)]">{t('tasks.concurrency')}</span>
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

          <AppButtonGroup aria-label={t('tasks.batchToolbarLabel')}>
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
          <p className="text-[13px] font-medium text-[var(--text-2)]">{emptyText}</p>
          {showGoDownload && (
            <AppButton variant="accent" size="sm" onClick={() => navigateTo('workbench')}>
              {t('tasks.goDownload')}
            </AppButton>
          )}
        </div>
      ) : (
        <AppCard className="overflow-hidden">
          <VirtualRows
            items={filtered}
            getKey={taskKey}
            estimateSize={88}
            renderRow={(task) => (
              <TaskRow
                task={task}
                queuePosition={queuePositions.get(task.id) ?? 0}
                expanded={expandedIds.has(task.id)}
                selecting={selecting}
                selected={selectedIds.has(task.id)}
                onOpenMenu={setMenuTarget}
              />
            )}
          />
        </AppCard>
      )}

      {menuTarget && (
        <TaskMenu
          key={`${menuTarget.taskId}:${menuTarget.x}:${menuTarget.y}`}
          target={menuTarget}
          onClose={closeMenu}
        />
      )}

      {barRendered && (
        <ActionBar>
        <div className="tasks-batch-bar" data-state={barClosing ? 'closing' : 'open'}>
          <AppCard
            variant="glass"
            blur={12}
            tint={0.82}
            role="toolbar"
            aria-label={t('tasks.batchToolbarLabel')}
            className={`flex flex-wrap items-center justify-between gap-2 ${
              skinMaterial === 'liquid_glass' ? 'px-4 py-2.5' : 'border-0! bg-transparent! shadow-none!'
            }`}
          >
            <div className="flex min-w-0 flex-1 items-center gap-2.5">
              <span onClick={(e) => e.stopPropagation()} className="flex shrink-0 items-center">
                <AppCheckbox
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
                <span className="hidden truncate text-[12px] text-[var(--text-2)] tabular-nums sm:inline">
                  {t('tasks.batchHiddenCount', { count: hiddenSelectedCount })}
                </span>
              ) : selectedIds.size === 0 ? (
                <span className="hidden truncate text-[12px] text-[var(--text-2)] md:inline">{t('tasks.batchHint')}</span>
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
                      : 'h-7! gap-1! px-2.5! text-[12px]! text-[#c42b1c] dark:text-[#ff99a4]'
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
        </ActionBar>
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
