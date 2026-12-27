import { useEffect, useMemo, useState } from 'react'
import {
  ArrowRight,
  ChevronDown,
  Clipboard,
  Download,
  FlaskConical,
  Folder,
  RotateCcw,
  SlidersHorizontal,
} from 'lucide-react'
import type { PickFileSystemRequest, PickFileSystemResponse } from '@/contracts/generated'
import { cloneConfig, configFromDefaults, configsEqual, toBaseline, type MediaConfig } from '@/domain/mediaConfig'
import { useI18n } from '@/i18n'
import { presentRpcError, presentUrlDetection } from '@/presentation/diagnostics'
import { enumLabel, tierCapLabel } from '@/presentation/enums'
import { formatWhen } from '@/presentation/format'
import { isTaskFileMissing, taskExtensionLabel, taskThumbnailUrl } from '@/presentation/tasks'
import { invokeCommand, isMockHost } from '@/services/hostBridge'
import { SAMPLE_URLS } from '@/services/mock/mockData'
import { useAppStore } from '@/stores/useAppStore'
import { useQuickDownloadStore } from '@/stores/useQuickDownloadStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { useTasksStore } from '@/stores/useTasksStore'
import { useWorkbenchStore } from '@/stores/useWorkbenchStore'
import {
  AppActionButton,
  AppButton,
  AppCard,
  AppDrawer,
  AppDropdownMenu,
  AppDropdownMenuContent,
  AppDropdownMenuItem,
  AppDropdownMenuTrigger,
  AppInfoBar,
  AppQualityBadge,
  AppSwitch,
  AppTabs,
  AppThumbnail,
  showToast,
} from '@/components/facade'
import { DownloadOptionsBar } from './DownloadOptionsBar'
import { ListSizePrompt } from './ListSizePrompt'
import { PlaylistResultView } from './PlaylistResultView'
import { SingleResultView } from './SingleResultView'

type DeliverKind = MediaConfig['deliver']
const DELIVER_TABS: readonly DeliverKind[] = ['video', 'audio', 'subs', 'cover']

export function WorkbenchView() {
  const { t } = useI18n()
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')
  const settings = useAppStore((s) => s.settings)
  const defaultDownloadDir = useAppStore((s) => s.defaultDownloadDir)
  const pendingExternalUrl = useAppStore((s) => s.pendingExternalUrl)
  const setPendingExternalUrl = useAppStore((s) => s.setPendingExternalUrl)
  const navigateTo = useAppStore((s) => s.navigateTo)

  const tasks = useTasksStore((s) => s.tasks)
  const controlTask = useTasksStore((s) => s.controlTask)

  const rawInput = useWorkbenchStore((s) => s.rawInput)
  const mode = useWorkbenchStore((s) => s.mode)
  const errorText = useWorkbenchStore((s) => s.errorText)
  const parsedTargets = useWorkbenchStore((s) => s.parsedTargets)
  const presetConfig = useWorkbenchStore((s) => s.presetConfig)
  const presetDirty = Boolean(
    settings && !configsEqual(toBaseline(presetConfig), configFromDefaults(settings.defaultPreset)),
  )

  const setRawInput = useWorkbenchStore((s) => s.setRawInput)
  const setPresetConfig = useWorkbenchStore((s) => s.setPresetConfig)
  const savePresetAsDefault = useWorkbenchStore((s) => s.savePresetAsDefault)
  const resetPresetToDefault = useWorkbenchStore((s) => s.resetPresetToDefault)
  const parseAndRoute = useWorkbenchStore((s) => s.parseAndRoute)
  const quickDownload = useQuickDownloadStore((s) => s.run)
  const quickBusy = useQuickDownloadStore((s) => s.busy)
  const saveSettings = useAppStore((s) => s.saveSettings)
  const autoDownload = Boolean(settings?.autoDownloadOnPaste)

  const [presetDrawerOpen, setPresetDrawerOpen] = useState(false)

  useEffect(() => {
    if (!pendingExternalUrl) return
    const url = pendingExternalUrl
    setPendingExternalUrl(null)
    setRawInput(url)
    void parseAndRoute()
  }, [pendingExternalUrl, setPendingExternalUrl, setRawInput, parseAndRoute])

  const detection = presentUrlDetection(parsedTargets)
  const recentTasks = useMemo(
    () =>
      tasks
        .filter((x) => x.status === 'completed' && !isTaskFileMissing(x))
        .sort((a, b) => (b.completedAtMs ?? 0) - (a.completedAtMs ?? 0))
        .slice(0, 4),
    [tasks],
  )
  const presetDir = presetConfig.outputDir || settings?.defaultPreset.outputDirectory || defaultDownloadDir
  const presetSummary = `${enumLabel('Deliver', presetConfig.deliver)} · ${tierCapLabel(presetConfig.tier)} · ${enumLabel('ContainerKind', presetConfig.container)}`

  async function pasteClipboard() {
    try {
      const txt = await navigator.clipboard.readText()
      if (!txt.trim()) {
        showToast(t('workbench.clipboardEmpty'), 'info')
        return
      }
      setRawInput(txt)
      if (autoDownload) void quickDownload(txt, 'paste')
    } catch {
      showToast(t('workbench.clipboardEmpty'), 'info')
    }
  }

  async function handleAnalyze(): Promise<void> {
    if (!detection.ok && !rawInput.trim()) return
    await parseAndRoute()
  }

  async function toggleAutoDownload(next: boolean) {
    if (!settings) return
    try {
      await saveSettings({ ...settings, autoDownloadOnPaste: next })
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    }
  }

  async function pickPresetFolder() {
    try {
      const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
        mode: 'folder',
        title: t('receipt.pickFolderTitle'),
        initialDirectory: presetDir,
        filter: null,
        defaultFileName: null,
      })
      if (!picked.cancelled && picked.selectedPath) {
        const next = cloneConfig(presetConfig)
        next.outputDir = picked.selectedPath
        setPresetConfig(next)
      }
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    }
  }

  async function handleSavePresetDefault() {
    const ok = await savePresetAsDefault()
    if (ok) showToast(t('workbench.presetSavedToast'), 'success')
  }

  if (mode === 'loading') {
    return (
      <div className="mx-auto w-full max-w-[1120px] space-y-4" aria-busy="true">
        <AppCard className="flex items-center gap-4 p-4">
          <div className="h-[135px] w-[240px] shrink-0 animate-pulse app-inset bg-[var(--muted)]" />
          <div className="flex-1 space-y-3">
            <div className="h-6 w-2/3 animate-pulse rounded-lg bg-[var(--muted)]" />
            <div className="h-4 w-1/2 animate-pulse rounded-lg bg-[var(--muted)]" />
          </div>
        </AppCard>
        <div className="h-11 w-96 animate-pulse rounded-full bg-[var(--muted)]" />
        <div className="h-24 animate-pulse app-inset bg-[var(--muted)]" />
        <div className="h-24 animate-pulse app-inset bg-[var(--muted)]" />
      </div>
    )
  }

  if (mode === 'single') {
    return <SingleResultView />
  }

  if (mode === 'list') {
    return <PlaylistResultView />
  }

  return (
    <section className="mx-auto flex w-full max-w-[840px] flex-1 flex-col">
      {/* The page is one column, balanced in the window: free space goes above, below and between. */}
      <div className="my-auto flex flex-col gap-6 py-4">
        <div className="flex flex-wrap items-center justify-between gap-4">
          <h1 className="app-title">{t('workbench.title')}</h1>
          <AppTabs<DeliverKind>
            aria-label={t('workbench.deliverLabel')}
            options={DELIVER_TABS.map((d) => ({ value: d, label: enumLabel('Deliver', d) }))}
            value={presetConfig.deliver === 'vonly' ? 'video' : presetConfig.deliver}
            onValueChange={(next) => {
              const config = cloneConfig(presetConfig)
              config.deliver = next
              setPresetConfig(config)
            }}
          />
        </div>

        {errorText && (
          <AppInfoBar tone="critical" title={t('workbench.extractFailedTitle')} message={errorText} />
        )}

        <AppCard className="flex flex-col gap-5 p-6">
          <div className="flex items-center justify-between gap-3">
            <span className="text-[15px] font-medium text-[var(--text-1)]">{t('workbench.inputLabel')}</span>
            <div className="flex flex-wrap items-center justify-end gap-2">
              <span className="mr-1 inline-flex" title={t('workbench.autoDownloadHint')}>
                <AppSwitch
                  size="sm"
                  label={t('workbench.autoDownload')}
                  checked={autoDownload}
                  onChange={(next) => void toggleAutoDownload(next)}
                />
              </span>
              <AppButton
                size="sm"
                variant="clear"
                icon={<Clipboard className="size-4" />}
                onClick={() => void pasteClipboard()}
              >
                {t('workbench.pasteFromClipboard')}
              </AppButton>
              {(isMockHost() || Boolean(settings?.developerMode)) && (
                <AppDropdownMenu from="top">
                  <AppDropdownMenuTrigger className="h-8! px-3.5! text-[14px]! font-medium!">
                    <FlaskConical className="size-3.5" aria-hidden="true" />
                    <span>{t('workbench.mockSamplesBtn')}</span>
                    <ChevronDown className="size-3.5 opacity-60" aria-hidden="true" />
                  </AppDropdownMenuTrigger>
                  <AppDropdownMenuContent align="end" className="w-[220px]">
                    <AppDropdownMenuItem onSelect={() => setRawInput(SAMPLE_URLS.single)}>
                      {t('workbench.sampleSingle')}
                    </AppDropdownMenuItem>
                    <AppDropdownMenuItem onSelect={() => setRawInput(SAMPLE_URLS.compound)}>
                      {t('workbench.sampleCompound')}
                    </AppDropdownMenuItem>
                    <AppDropdownMenuItem onSelect={() => setRawInput(SAMPLE_URLS.playlist)}>
                      {t('workbench.samplePlaylist')}
                    </AppDropdownMenuItem>
                    <AppDropdownMenuItem onSelect={() => setRawInput(SAMPLE_URLS.channel)}>
                      {t('workbench.sampleChannel')}
                    </AppDropdownMenuItem>
                    <AppDropdownMenuItem onSelect={() => setRawInput(SAMPLE_URLS.bad)} destructive>
                      {t('workbench.sampleBad')}
                    </AppDropdownMenuItem>
                  </AppDropdownMenuContent>
                </AppDropdownMenu>
              )}
            </div>
          </div>

          <div className="flex flex-col gap-2.5">
            <div
              className={
                isGlass
                  ? 'rounded-[18px] border border-transparent bg-[var(--field-bg)] transition-[border-color,box-shadow] duration-150 focus-within:border-[var(--accent)] focus-within:shadow-[0_0_0_3px_var(--accent-soft)]'
                  : 'relative rounded-[10px] border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] transition-[background-color,border-color,box-shadow] duration-[120ms] focus-within:border-[var(--accent)] focus-within:bg-[var(--card-solid)] focus-within:shadow-[inset_0_0_0_1px_var(--accent)]'
              }
            >
              <textarea
                rows={3}
                value={rawInput}
                aria-label={t('workbench.inputLabel')}
                placeholder={t('workbench.inputPlaceholder')}
                onChange={(e) => setRawInput(e.target.value)}
                onPaste={(e) => {
                  // The text still lands in the box: it stays there if nothing could be downloaded.
                  if (autoDownload) void quickDownload(e.clipboardData.getData('text/plain'), 'paste')
                }}
                onKeyDown={(e) => {
                  if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') {
                    e.preventDefault()
                    void handleAnalyze()
                  }
                }}
                className="block w-full resize-none bg-transparent px-4 py-3 text-[15px] leading-7 text-[var(--text-1)] outline-none placeholder:text-[var(--text-3)]"
              />
            </div>
            <div className="flex min-h-6 items-center gap-3 text-[12px] text-[var(--text-2)]">
              {detection.tone === 'ok' || detection.tone === 'bad' ? (
                <AppQualityBadge
                  badge={{ key: 'detect', text: detection.text, tone: detection.tone === 'ok' ? 'green' : 'red' }}
                />
              ) : (
                <span className="truncate">{detection.text}</span>
              )}
              {detection.hint && <span className="truncate">{detection.hint}</span>}
              <span className="ml-auto hidden shrink-0 sm:inline">{t('workbench.shortcutHint')}</span>
            </div>
            <ListSizePrompt />
          </div>

          <div className="flex flex-wrap items-center justify-between gap-3">
            <AppButton
              size="md"
              variant="subtle"
              title={t('workbench.tunePresetBtn')}
              icon={<SlidersHorizontal className="size-4" />}
              onClick={() => setPresetDrawerOpen(true)}
              className="-ml-3"
            >
              {presetSummary}
            </AppButton>
            <div className="flex shrink-0 items-center gap-3">
              <AppButton
                size="md"
                variant="clear"
                disabled={!detection.ok || quickBusy}
                icon={<Download className="size-4" />}
                onClick={() => void quickDownload(rawInput, 'button')}
              >
                {t('workbench.quickDownload')}
              </AppButton>

              <AppActionButton
                material="tinted"
                size="md"
                disabled={!detection.ok}
                icon={<ArrowRight className="size-4" />}
                iconPosition="end"
                pendingLabel={t('common.loading')}
                onAction={handleAnalyze}
              >
                {t('workbench.analyze')}
              </AppActionButton>
            </div>
          </div>
        </AppCard>

        <div className="mt-4 flex flex-col gap-3">
          <div className="flex min-h-8 items-center justify-between">
            <h2 className="text-[16px] font-semibold text-[var(--text-1)]">{t('workbench.recentTitle')}</h2>
            {recentTasks.length > 0 && (
              <AppButton size="sm" variant="subtle" onClick={() => navigateTo('tasks')}>
                {t('workbench.viewTasks')}
              </AppButton>
            )}
          </div>

          {recentTasks.length > 0 ? (
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              {recentTasks.map((task) => (
                <button
                  key={task.id}
                  type="button"
                  title={t('tasks.actOpenFolder')}
                  onClick={() => void controlTask(task.id, 'open_folder')}
                  className="app-sheet app-recent flex cursor-pointer items-center gap-4 p-3 text-left focus-visible:outline-2 focus-visible:outline-[var(--accent)]"
                >
                  <AppThumbnail src={taskThumbnailUrl(task)} width={120} />
                  <span className="min-w-0 flex-1">
                    <span className="line-clamp-2 text-[14px] leading-[21px] text-[var(--text-1)]">{task.title}</span>
                    <span className="mt-1 block truncate text-[12px] leading-5 text-[var(--text-2)] tabular-nums">
                      {[taskExtensionLabel(task), formatWhen(task.completedAtMs ?? task.updatedAtMs)].filter(Boolean).join(' · ')}
                    </span>
                  </span>
                </button>
              ))}
            </div>
          ) : (
            <AppCard className="p-8 text-center text-[14px] text-[var(--text-2)]">{t('workbench.recentEmptyHint')}</AppCard>
          )}
        </div>
      </div>

      <AppDrawer
        open={presetDrawerOpen}
        onClose={() => setPresetDrawerOpen(false)}
        title={t('workbench.presetTitle')}
        subtitle={t('workbench.presetSubtitle')}
        footer={
          <div className="flex flex-wrap items-center justify-end gap-2">
            {presetDirty && (
              <AppButton
                size="sm"
                variant="subtle"
                icon={<RotateCcw className="size-3.5" />}
                onClick={resetPresetToDefault}
              >
                {t('workbench.presetReset')}
              </AppButton>
            )}
            <AppButton size="sm" disabled={!presetDirty} onClick={() => void handleSavePresetDefault()}>
              {t('workbench.presetSaveDefault')}
            </AppButton>
            <AppButton size="sm" variant="accent" onClick={() => setPresetDrawerOpen(false)}>
              {t('common.done')}
            </AppButton>
          </div>
        }
      >
        <div className="flex flex-col gap-4">
          <DownloadOptionsBar
            value={presetConfig}
            onChange={setPresetConfig}
            showDeliver
            showTier
            isList
            inDrawer
          />
          <AppCard className="flex items-center justify-between gap-3 p-3.5">
            <div className="flex min-w-0 items-center gap-2 text-[12px] text-[var(--text-2)]">
              <Folder className="size-4 shrink-0" aria-hidden="true" />
              <span className="truncate" title={presetDir}>
                {t('workbench.saveTo')}: {presetDir}
              </span>
            </div>
            <AppButton size="sm" variant="subtle" onClick={() => void pickPresetFolder()}>
              {t('common.change')}
            </AppButton>
          </AppCard>
        </div>
      </AppDrawer>
    </section>
  )
}
