import { useEffect, useState } from 'react'
import { ArrowLeft, Captions, List } from 'lucide-react'
import type { PickFileSystemRequest, PickFileSystemResponse } from '@/contracts/generated'
import { cloneConfig } from '@/domain/mediaConfig'
import { selectedVideo } from '@/domain/mediaFacts'
import { resolvePlanNoteAction } from '@/domain/planActions'
import { useI18n } from '@/i18n'
import { videoStreamBadges } from '@/presentation/badges'
import { presentRpcError } from '@/presentation/diagnostics'
import { formatClock } from '@/presentation/format'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { useTasksStore } from '@/stores/useTasksStore'
import { useWorkbenchStore } from '@/stores/useWorkbenchStore'
import {
  AppButton,
  AppCard,
  AppInfoBar,
  AppQualityBadge,
  AppTabs,
  AppThumbnail,
  showToast,
} from '@/components/facade'
import { MediaConfigPanel } from './MediaConfigPanel'
import { DownloadSummaryCard } from './DownloadSummaryCard'

export function SingleResultView() {
  const { t } = useI18n()
  const singleMedia = useWorkbenchStore((s) => s.singleMedia)
  const singlePlan = useWorkbenchStore((s) => s.singlePlan)
  const singleConfig = useWorkbenchStore((s) => s.singleConfig)
  const isCompound = useWorkbenchStore((s) => s.isCompound)
  const compoundScope = useWorkbenchStore((s) => s.compoundScope)
  const reparseSourceTask = useWorkbenchStore((s) => s.reparseSourceTask)
  const updateSingleConfig = useWorkbenchStore((s) => s.updateSingleConfig)
  const switchCompoundScope = useWorkbenchStore((s) => s.switchCompoundScope)
  const reparseCurrentSingle = useWorkbenchStore((s) => s.reparseCurrentSingle)
  const exitGuestModeAndReparseSingle = useWorkbenchStore((s) => s.exitGuestModeAndReparseSingle)
  const enqueueSingle = useWorkbenchStore((s) => s.enqueueSingle)
  const clearReparseSource = useWorkbenchStore((s) => s.clearReparseSource)
  const resetWorkspace = useWorkbenchStore((s) => s.resetWorkspace)

  const navigateTo = useAppStore((s) => s.navigateTo)
  const defaultDownloadDir = useAppStore((s) => s.defaultDownloadDir)
  const settings = useAppStore((s) => s.settings)
  const youtubeAuth = useAppStore((s) => s.youtubeAuth)
  const controlTask = useTasksStore((s) => s.controlTask)
  const revealNewTasks = useTasksStore((s) => s.revealNewTasks)

  const [enqueueBusy, setEnqueueBusy] = useState(false)

  const isGuestNow =
    Boolean(settings?.temporaryAnonymousMode) ||
    !(youtubeAuth?.hasSavedCookie && youtubeAuth?.hasValidAuthMarker)
  const currentProfId =
    youtubeAuth?.profiles.find((p) => p.isActive)?.profileId ??
    youtubeAuth?.activeProfileId ??
    youtubeAuth?.profiles[0]?.profileId ??
    null
  // Read as a visitor is fine with any account: visitor and account are both tried anyway.
  const singleAuthStale = Boolean(
    singleMedia &&
      !singleMedia.resolvedAsGuest &&
      (isGuestNow || (currentProfId && singleMedia.accountScopeKey !== currentProfId)),
  )

  useEffect(() => {
    const thumb = singleMedia?.summary.previewThumbnailUrl ?? null
    useSkinStore.getState().setActiveCoverUrl(thumb)
    return () => {
      useSkinStore.getState().setActiveCoverUrl(null)
    }
  }, [singleMedia?.summary.previewThumbnailUrl])

  if (!singleMedia) return null

  const heroBadges = (() => {
    const v = selectedVideo(singleMedia, singlePlan)
    if (!v) return []
    return videoStreamBadges(v, t)
  })()

  async function handleRemoveReparseSource() {
    if (!reparseSourceTask) return
    await controlTask(reparseSourceTask.id, 'remove', false)
    clearReparseSource()
    showToast(t('workbench.reparseOriginalRemoved'), 'info')
  }

  async function pickOutputDir() {
    try {
      const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
        mode: 'folder',
        title: t('receipt.pickFolderTitle'),
        initialDirectory: singleConfig.outputDir || settings?.defaultPreset.outputDirectory || defaultDownloadDir,
        filter: null,
        defaultFileName: null,
      })
      if (!picked.cancelled && picked.selectedPath) {
        const next = cloneConfig(singleConfig)
        next.outputDir = picked.selectedPath
        await updateSingleConfig(next)
      }
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    }
  }

  function handleNoteAction(actionCode: string) {
    if (actionCode === 'exit_guest_mode') {
      void exitGuestModeAndReparseSingle().catch((err) => showToast(presentRpcError(err), 'critical'))
      return
    }
    const res = resolvePlanNoteAction(actionCode, singleConfig)
    if (res.nextConfig) {
      void updateSingleConfig(res.nextConfig)
    } else if (res.settingsSection) {
      navigateTo('settings', res.settingsSection)
    }
  }

  async function handleDownload() {
    if (enqueueBusy) return
    setEnqueueBusy(true)
    try {
      const isReparse = Boolean(reparseSourceTask)
      const ok = await enqueueSingle()
      if (ok) {
        resetWorkspace(true)
        revealNewTasks()
        navigateTo('tasks')
        showToast(isReparse ? t('workbench.enqueuedReparseToast') : t('workbench.enqueuedSingleToast'), 'success')
      }
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    } finally {
      setEnqueueBusy(false)
    }
  }

  return (
    <div className="mx-auto flex w-full max-w-[1120px] flex-1 flex-col gap-5">
      {singleAuthStale && (
        <AppInfoBar
          tone="info"
          compact
          title={t('workbench.authChangedTitle')}
          message={t('workbench.authChangedDesc')}
          actions={
            <AppButton size="sm" variant="accent" onClick={() => void reparseCurrentSingle()}>
              {t('workbench.reparseNow')}
            </AppButton>
          }
        />
      )}

      {reparseSourceTask && (
        <AppInfoBar
          tone="info"
          compact
          title={t('workbench.reparseTitle', { title: reparseSourceTask.title })}
          message={t('workbench.reparseDesc')}
          actions={
            <div className="flex items-center gap-2">
              <AppButton size="sm" onClick={() => void handleRemoveReparseSource()}>
                {t('workbench.reparseRemoveOriginal')}
              </AppButton>
              <AppButton size="sm" variant="subtle" onClick={() => navigateTo('tasks')}>
                {t('workbench.reparseBackToTasks')}
              </AppButton>
            </div>
          }
        />
      )}

      <AppCard className="p-5">
        <div className="flex flex-wrap items-center gap-6">
          <AppThumbnail src={singleMedia.summary.previewThumbnailUrl} width={224} />

          <div className="min-w-0 flex-1 space-y-2.5">
            <h2 className="line-clamp-2 text-[20px] leading-7 font-semibold text-[var(--text-1)]">
              {singleMedia.summary.title}
            </h2>

            <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-[12px] text-[var(--text-2)]">
              {singleMedia.summary.channelName && <span>{singleMedia.summary.channelName}</span>}
              {singleMedia.summary.durationSeconds && (
                <span className="tabular-nums">{formatClock(singleMedia.summary.durationSeconds)}</span>
              )}
              {singleMedia.chaptersCount > 0 && (
                <span className="inline-flex items-center gap-1">
                  <List className="size-3.5" aria-hidden="true" />
                  {t('workbench.chaptersCount', { count: singleMedia.chaptersCount })}
                </span>
              )}
              {singleMedia.subtitleTracks.length > 0 && (
                <span className="inline-flex items-center gap-1">
                  <Captions className="size-3.5" aria-hidden="true" />
                  {t('workbench.subtitlesAvailableCount', { count: singleMedia.subtitleTracks.length })}
                </span>
              )}
            </div>

            {heroBadges.length > 0 && (
              <div className="flex flex-wrap gap-1.5">
                {heroBadges.map((b) => (
                  <AppQualityBadge key={`${b.key}-${b.text}`} badge={b} compact />
                ))}
              </div>
            )}
          </div>

          <div className="flex flex-col items-end gap-2">
            <AppButton
              size="sm"
              variant="clear"
              icon={<ArrowLeft className="size-3.5" />}
              onClick={() => resetWorkspace(false)}
            >
              {t('workbench.changeLink')}
            </AppButton>

            {isCompound && (
              <AppTabs<'one' | 'list'>
                aria-label={t('workbench.scopeLabel')}
                size="sm"
                options={[
                  { value: 'one', label: t('workbench.scopeSingle') },
                  {
                    value: 'list',
                    label: t('workbench.scopePlaylist'),
                  },
                ]}
                value={compoundScope}
                onValueChange={(scope) => void switchCompoundScope(scope)}
              />
            )}
          </div>
        </div>
      </AppCard>

      <MediaConfigPanel
        value={singleConfig}
        onChange={(next) => void updateSingleConfig(next)}
        media={singleMedia}
        plan={singlePlan}
        onApplyNoteAction={handleNoteAction}
      />

      <DownloadSummaryCard
        config={singleConfig}
        media={singleMedia}
        plan={singlePlan}
        title={singleMedia.summary.title}
        busy={enqueueBusy}
        onDownload={handleDownload}
        onChangeDir={() => void pickOutputDir()}
        onApplyNoteAction={handleNoteAction}
      />
    </div>
  )
}
