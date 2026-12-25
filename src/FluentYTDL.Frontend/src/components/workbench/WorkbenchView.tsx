import { useEffect, useState } from 'react'
import { GlassLayer, type GlassOptics } from '@/components/liquid-glass'
import {
  ArrowRight,
  ChevronDown,
  Clipboard,
  Download,
  FlaskConical,
  Folder,
  Link2,
  RotateCcw,
  SlidersHorizontal,
} from 'lucide-react'
import type { PickFileSystemRequest, PickFileSystemResponse } from '@/contracts/generated'
import { cloneConfig, configFromDefaults, configsEqual, toBaseline } from '@/domain/mediaConfig'
import { useI18n } from '@/i18n'
import { presentRpcError, presentUrlDetection } from '@/presentation/diagnostics'
import { enumLabel, tierCapLabel } from '@/presentation/enums'
import { formatWhen } from '@/presentation/format'
import { invokeCommand, isMockHost } from '@/services/hostBridge'
import { SAMPLE_URLS } from '@/services/mock/mockData'
import { useAppStore } from '@/stores/useAppStore'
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
  showToast,
} from '@/components/facade'
import { DownloadOptionsBar } from './DownloadOptionsBar'
import { PlaylistResultView } from './PlaylistResultView'
import { SingleResultView } from './SingleResultView'

const URL_TEXTAREA_OPTICS: GlassOptics = {
  outlineColor: '#000000',
  outlineAlpha: 0.10,
  outlineWidth: 0.75,
  inner: 0.25,
  reflection: 0.25,
  caustic: 0.25,
  rim: 0.75,
  mirror: 0.25,
  saturation: 1.8,
  shadow: 0.4,
  shadowFlush: true,
}

export function WorkbenchView() {
  const { t } = useI18n()
  const skinMaterial = useSkinStore((s) => s.material)
  const settings = useAppStore((s) => s.settings)
  const defaultDownloadDir = useAppStore((s) => s.defaultDownloadDir)
  const pendingExternalUrl = useAppStore((s) => s.pendingExternalUrl)
  const setPendingExternalUrl = useAppStore((s) => s.setPendingExternalUrl)
  const navigateTo = useAppStore((s) => s.navigateTo)

  const tasks = useTasksStore((s) => s.tasks)
  const revealNewTasks = useTasksStore((s) => s.revealNewTasks)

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
  const quickDownload = useWorkbenchStore((s) => s.quickDownload)

  const [presetDrawerOpen, setPresetDrawerOpen] = useState(false)
  const [quickBusy, setQuickBusy] = useState(false)

  useEffect(() => {
    if (!pendingExternalUrl) return
    const url = pendingExternalUrl
    setPendingExternalUrl(null)
    setRawInput(url)
    void parseAndRoute()
  }, [pendingExternalUrl, setPendingExternalUrl, setRawInput, parseAndRoute])

  const detection = presentUrlDetection(parsedTargets)
  const recentTasks = tasks.slice(0, 5)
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
    } catch {
      showToast(t('workbench.clipboardEmpty'), 'info')
    }
  }

  async function handleAnalyze(): Promise<void> {
    if (!detection.ok && !rawInput.trim()) return
    await parseAndRoute()
  }

  async function handleQuickDownload(): Promise<void> {
    if (quickBusy || !rawInput.trim()) return
    setQuickBusy(true)
    try {
      const outcome = await quickDownload()
      if (outcome) {
        revealNewTasks()
        navigateTo('tasks')
        showToast(
          outcome.kind === 'batch'
            ? t('workbench.enqueuedPresetBatchToast', { count: outcome.count })
            : t('workbench.enqueuedPresetSingleToast'),
          'success',
        )
      }
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    } finally {
      setQuickBusy(false)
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
      <div className="mx-auto w-full max-w-[920px] space-y-4 pt-2" aria-busy="true">
        <AppCard variant="glass" blur={6} tint={0.62} className="flex items-center gap-4 p-5">
          <div className="h-[135px] w-[240px] shrink-0 animate-pulse rounded-2xl bg-[var(--muted)]" />
          <div className="flex-1 space-y-3">
            <div className="h-6 w-2/3 animate-pulse rounded-lg bg-[var(--muted)]" />
            <div className="h-4 w-1/2 animate-pulse rounded-lg bg-[var(--muted)]" />
          </div>
        </AppCard>
        <div className="h-11 w-96 animate-pulse rounded-full bg-[var(--muted)]" />
        <div className="h-24 animate-pulse rounded-2xl bg-[var(--muted)]" />
        <div className="h-24 animate-pulse rounded-2xl bg-[var(--muted)]" />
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
    <section className="mx-auto flex w-full max-w-[860px] flex-col gap-5 pt-2">
      <div className="flex items-center justify-between">
        <h1 className="text-[24px] font-semibold tracking-tight text-[var(--text-1)]">
          {t('workbench.title')}
        </h1>
        <AppButton
          size="sm"
          variant="clear"
          icon={<SlidersHorizontal className="size-3.5" />}
          onClick={() => setPresetDrawerOpen(true)}
        >
          {t('workbench.tunePresetBtn')} · {presetSummary}
        </AppButton>
      </div>

      {errorText && (
        <AppInfoBar
          tone="critical"
          title={t('workbench.extractFailedTitle')}
          message={errorText}
        />
      )}

      <AppCard variant="glass" blur={8} tint={0.64} className="p-5">
        <div className="flex flex-col gap-3.5">
          <div className="flex items-center justify-between gap-2">
            <div className="inline-flex items-center gap-2 text-xs font-medium text-[var(--text-2)]">
              <Link2 className="size-4 text-[var(--accent-text)]" aria-hidden="true" />
              <span>{t('workbench.inputLabel')}</span>
            </div>
            <div className="flex items-center gap-2">
              <AppButton
                size="sm"
                variant="subtle"
                icon={<Clipboard className="size-3.5" />}
                onClick={() => void pasteClipboard()}
              >
                {t('workbench.pasteFromClipboard')}
              </AppButton>

              {(isMockHost() || Boolean(settings?.developerMode)) && (
                <AppDropdownMenu from="top">
                  <AppDropdownMenuTrigger className="h-8! px-3.5! text-[13px]! font-medium!">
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

          {skinMaterial === 'liquid_glass' ? (
            <div
              data-glass-host=""
              className="relative rounded-2xl border border-black/10 bg-white/70 dark:border-white/15 dark:bg-neutral-900/65 has-[textarea:focus]:ring-2 has-[textarea:focus]:ring-[#007aff]/45"
            >
              <GlassLayer
                material="clear"
                blur={4}
                tint={0.78}
                swell={false}
                pull={false}
                optics={URL_TEXTAREA_OPTICS}
              />
              <textarea
                rows={3}
                value={rawInput}
                aria-label={t('workbench.inputLabel')}
                placeholder={t('workbench.inputPlaceholder')}
                onChange={(e) => setRawInput(e.target.value)}
                onKeyDown={(e) => {
                  if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') {
                    e.preventDefault()
                    void handleAnalyze()
                  }
                }}
                className="relative z-10 block w-full resize-none rounded-2xl bg-transparent px-4 py-3 text-[14px] leading-relaxed text-[var(--text-1)] outline-none placeholder:text-[var(--text-3)]"
              />
            </div>
          ) : (
            <div className="relative rounded-[6px] border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] transition-colors duration-[83ms] focus-within:bg-[var(--card-solid)] after:pointer-events-none after:absolute after:inset-x-[1px] after:bottom-[-1px] after:h-[2px] after:origin-center after:scale-x-0 after:rounded-b-[6px] after:bg-[var(--accent)] after:transition-transform after:duration-150 after:ease-[cubic-bezier(0,0,0,1)] focus-within:after:scale-x-100">
              <textarea
                rows={3}
                value={rawInput}
                aria-label={t('workbench.inputLabel')}
                placeholder={t('workbench.inputPlaceholder')}
                onChange={(e) => setRawInput(e.target.value)}
                onKeyDown={(e) => {
                  if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') {
                    e.preventDefault()
                    void handleAnalyze()
                  }
                }}
                className="block w-full resize-none bg-transparent px-3.5 py-2.5 text-[14px] leading-relaxed text-[var(--text-1)] outline-none placeholder:text-[var(--text-3)]"
              />
            </div>
          )}

          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex min-w-0 flex-1 items-center gap-2">
              <AppQualityBadge
                badge={{
                  key: 'detect',
                  text: detection.text,
                  tone: detection.tone === 'ok' ? 'green' : detection.tone === 'bad' ? 'red' : 'gray',
                }}
              />
              {detection.hint && <span className="truncate text-xs text-[var(--text-2)]">{detection.hint}</span>}
              {!detection.hint && (
                <span className="hidden text-xs text-[var(--text-3)] sm:inline">{t('workbench.shortcutHint')}</span>
              )}
            </div>

            <div className="flex shrink-0 items-center gap-2">
              <AppButton
                size="md"
                variant="clear"
                disabled={!detection.ok || quickBusy}
                icon={<Download className="size-4" />}
                onClick={() => void handleQuickDownload()}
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
        </div>
      </AppCard>

      <div className="space-y-2.5">
        <div className="flex items-center justify-between">
          <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('workbench.recentTitle')}</h2>
          {recentTasks.length > 0 && (
            <AppButton size="sm" variant="subtle" onClick={() => navigateTo('tasks')}>
              {t('workbench.viewTasks')}
            </AppButton>
          )}
        </div>

        {recentTasks.length > 0 ? (
          <div className="flex flex-col gap-2">
            {recentTasks.map((task) => (
              <AppCard
                key={task.id}
                className="flex cursor-pointer items-center justify-between gap-3 px-4 py-2.5 transition-colors hover:bg-[var(--overlay-hover)]"
                onClick={() => navigateTo('tasks')}
              >
                <div className="min-w-0 flex-1">
                  <div className="truncate text-[13.5px] font-medium text-[var(--text-1)]">{task.title}</div>
                  <div className="truncate text-xs text-[var(--text-2)]">{task.url}</div>
                </div>
                <span className="shrink-0 text-xs text-[var(--text-2)] tabular-nums">
                  {formatWhen(task.completedAtMs ?? task.updatedAtMs)}
                </span>
              </AppCard>
            ))}
          </div>
        ) : (
          <AppCard className="p-6 text-center text-sm text-[var(--text-2)]">
            {t('workbench.recentEmptyHint')}
          </AppCard>
        )}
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
            <div className="flex min-w-0 items-center gap-2 text-xs text-[var(--text-2)]">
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
