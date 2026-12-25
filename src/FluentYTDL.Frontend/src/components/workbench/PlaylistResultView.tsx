import { useMemo, useState } from 'react'
import { ArrowLeft, Search, SlidersHorizontal, Square } from 'lucide-react'
import type { ChannelTabKind, PickFileSystemRequest, PickFileSystemResponse } from '@/contracts/generated'
import { cloneConfig, isVideoDeliver } from '@/domain/mediaConfig'
import { estimateBlind, estimatePlanSize, selectedAudio, selectedVideo } from '@/domain/mediaFacts'
import { resolvePlanNoteAction } from '@/domain/planActions'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { enumLabel, tierCapLabel } from '@/presentation/enums'
import { formatApproxBytes, formatClock } from '@/presentation/format'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useTasksStore } from '@/stores/useTasksStore'
import { useWorkbenchStore } from '@/stores/useWorkbenchStore'
import {
  AppButton,
  AppCard,
  AppCheckbox,
  AppInfoBar,
  AppInput,
  AppQualityBadge,
  AppTabs,
  AppThumbnail,
  showToast,
} from '@/components/facade'
import { DownloadOptionsBar } from './DownloadOptionsBar'
import { DownloadSummaryCard } from './DownloadSummaryCard'
import { PlaylistItemDrawer } from './PlaylistItemDrawer'

export function PlaylistResultView() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const youtubeAuth = useAppStore((s) => s.youtubeAuth)
  const defaultDownloadDir = useAppStore((s) => s.defaultDownloadDir)
  const navigateTo = useAppStore((s) => s.navigateTo)
  const revealNewTasks = useTasksStore((s) => s.revealNewTasks)

  const listKind = useWorkbenchStore((s) => s.listKind)
  const channelTab = useWorkbenchStore((s) => s.channelTab)
  const playlistTitle = useWorkbenchStore((s) => s.playlistTitle)
  const playlistUploader = useWorkbenchStore((s) => s.playlistUploader)
  const channelFallbackTitle = useWorkbenchStore((s) => s.channelFallbackTitle)
  const channelFallbackThumb = useWorkbenchStore((s) => s.channelFallbackThumb)
  const playlistItems = useWorkbenchStore((s) => s.playlistItems)
  const playlistSelectedIds = useWorkbenchStore((s) => s.playlistSelectedIds)
  const playlistSearch = useWorkbenchStore((s) => s.playlistSearch)
  const playlistStreaming = useWorkbenchStore((s) => s.playlistStreaming)
  const batchConfig = useWorkbenchStore((s) => s.batchConfig)
  const itemOverrides = useWorkbenchStore((s) => s.itemOverrides)
  const itemMediaMap = useWorkbenchStore((s) => s.itemMediaMap)
  const itemPlanMap = useWorkbenchStore((s) => s.itemPlanMap)
  const listResolvedAsGuest = useWorkbenchStore((s) => s.listResolvedAsGuest)
  const listResolvedProfileId = useWorkbenchStore((s) => s.listResolvedProfileId)
  const isCompound = useWorkbenchStore((s) => s.isCompound)
  const compoundScope = useWorkbenchStore((s) => s.compoundScope)

  const isGuestNow =
    Boolean(settings?.temporaryAnonymousMode) ||
    !(youtubeAuth?.hasSavedCookie && youtubeAuth?.hasValidAuthMarker)
  const currentProfId =
    youtubeAuth?.profiles.find((p) => p.isActive)?.profileId ??
    youtubeAuth?.activeProfileId ??
    youtubeAuth?.profiles[0]?.profileId ??
    null
  const listAuthStale =
    listResolvedAsGuest !== null &&
    (isGuestNow !== listResolvedAsGuest || (!isGuestNow && listResolvedProfileId !== currentProfId))

  const setPlaylistSearch = useWorkbenchStore((s) => s.setPlaylistSearch)
  const togglePlaylistSelect = useWorkbenchStore((s) => s.togglePlaylistSelect)
  const togglePlaylistSelectAll = useWorkbenchStore((s) => s.togglePlaylistSelectAll)
  const updateBatchConfig = useWorkbenchStore((s) => s.updateBatchConfig)
  const switchChannelTab = useWorkbenchStore((s) => s.switchChannelTab)
  const switchCompoundScope = useWorkbenchStore((s) => s.switchCompoundScope)
  const cancelPlaylistStream = useWorkbenchStore((s) => s.cancelPlaylistStream)
  const inspectPlaylistItem = useWorkbenchStore((s) => s.inspectPlaylistItem)
  const enqueueSelectedListItems = useWorkbenchStore((s) => s.enqueueSelectedListItems)
  const reparseCurrentList = useWorkbenchStore((s) => s.reparseCurrentList)
  const resetWorkspace = useWorkbenchStore((s) => s.resetWorkspace)

  const [enqueueBusy, setEnqueueBusy] = useState(false)

  const filteredItems = useMemo(() => {
    const q = playlistSearch.trim().toLowerCase()
    if (!q) return playlistItems
    return playlistItems.filter((item) => item.title.toLowerCase().includes(q))
  }, [playlistItems, playlistSearch])

  const allSelected =
    filteredItems.length > 0 && filteredItems.every((it) => playlistSelectedIds.has(it.mediaId))
  const someSelected =
    !allSelected && filteredItems.some((it) => playlistSelectedIds.has(it.mediaId))

  const selectedTotalBytes = useMemo(
    () =>
      playlistItems
        .filter((i) => playlistSelectedIds.has(i.mediaId))
        .reduce((sum, item) => {
          const cfg = itemOverrides[item.mediaId] ?? batchConfig
          const media = itemMediaMap[item.mediaId]
          const plan = itemPlanMap[item.mediaId]
          if (media && plan) return sum + estimatePlanSize(media, plan, cfg)
          return sum + estimateBlind(cfg, item.durationSeconds, null)
        }, 0),
    [playlistItems, playlistSelectedIds, itemOverrides, batchConfig, itemMediaMap, itemPlanMap],
  )

  const displayTitle =
    playlistTitle ||
    channelFallbackTitle ||
    (listKind === 'channel'
      ? t('workbench.channelTitle')
      : listKind === 'batch'
        ? t('workbench.batchTitle')
        : t('workbench.playlistTitle'))

  const heroThumb = playlistItems[0]?.previewThumbnailUrl ?? channelFallbackThumb ?? null
  const customCount = Object.keys(itemOverrides).length

  async function pickBatchDir() {
    try {
      const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
        mode: 'folder',
        title: t('receipt.pickFolderTitle'),
        initialDirectory: batchConfig.outputDir || settings?.defaultPreset.outputDirectory || defaultDownloadDir,
        filter: null,
        defaultFileName: null,
      })
      if (!picked.cancelled && picked.selectedPath) {
        const next = cloneConfig(batchConfig)
        next.outputDir = picked.selectedPath
        updateBatchConfig(next)
      }
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    }
  }

  function handleNoteAction(actionCode: string) {
    const res = resolvePlanNoteAction(actionCode, batchConfig)
    if (res.nextConfig) updateBatchConfig(res.nextConfig)
    else if (res.settingsSection) navigateTo('settings', res.settingsSection)
  }

  async function handleEnqueueSelected() {
    if (enqueueBusy || playlistSelectedIds.size === 0) return
    setEnqueueBusy(true)
    try {
      const count = await enqueueSelectedListItems()
      if (count > 0) {
        resetWorkspace(true)
        revealNewTasks()
        navigateTo('tasks')
        showToast(t('workbench.enqueuedBatchToast', { count }), 'success')
      }
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    } finally {
      setEnqueueBusy(false)
    }
  }

  return (
    <div className="mx-auto flex w-full max-w-[1120px] flex-1 flex-col gap-4">
      {listAuthStale && (
        <AppInfoBar
          tone="info"
          compact
          title={t('workbench.authChangedTitle')}
          message={t('workbench.authChangedDesc')}
          actions={
            <AppButton size="sm" variant="accent" onClick={() => void reparseCurrentList()}>
              {t('workbench.reparseNow')}
            </AppButton>
          }
        />
      )}

      <AppCard variant="glass" blur={6} tint={0.62} className="p-4">
        <div className="flex flex-wrap items-center gap-4">
          <AppThumbnail src={heroThumb} width={160} />

          <div className="min-w-0 flex-1 space-y-1.5">
            <h2 className="truncate text-[17px] font-semibold text-[var(--text-1)]">{displayTitle}</h2>
            <div className="flex flex-wrap items-center gap-2 text-xs text-[var(--text-2)]">
              <span>
                {listKind === 'channel'
                  ? t('workbench.channelSource')
                  : listKind === 'batch'
                    ? t('workbench.batchSource')
                    : playlistUploader
                      ? t('workbench.playlistSource', { author: playlistUploader })
                      : t('workbench.playlistSourceSimple')}
              </span>
              <span>· {t('common.videoCount', { count: playlistItems.length })}</span>
              {playlistStreaming && (
                <span className="inline-flex items-center gap-1.5 font-medium text-[var(--accent-text)]">
                  · {t('workbench.streamingCount', { count: playlistItems.length })}
                </span>
              )}
            </div>

            {listKind === 'channel' && (
              <div className="pt-1">
                <AppTabs<ChannelTabKind>
                  aria-label={t('workbench.channelTabsLabel')}
                  size="sm"
                  options={[
                    { value: 'videos', label: t('workbench.channelTabVideos') },
                    { value: 'shorts', label: t('workbench.channelTabShorts') },
                    { value: 'streams', label: t('workbench.channelTabStreams') },
                  ]}
                  value={channelTab}
                  onValueChange={(tab) => void switchChannelTab(tab)}
                />
              </div>
            )}
          </div>

          <div className="flex flex-col items-end gap-2">
            <div className="flex items-center gap-2">
              {playlistStreaming && (
                <AppButton size="sm" variant="danger" icon={<Square className="size-3" />} onClick={cancelPlaylistStream}>
                  {t('workbench.stopStream')}
                </AppButton>
              )}
              <AppButton
                size="sm"
                variant="clear"
                icon={<ArrowLeft className="size-3.5" />}
                onClick={() => resetWorkspace(false)}
              >
                {t('workbench.changeLink')}
              </AppButton>
            </div>
            {isCompound && (
              <AppTabs<'one' | 'list'>
                aria-label={t('workbench.scopeLabel')}
                size="sm"
                options={[
                  { value: 'one', label: t('workbench.scopeSingle') },
                  { value: 'list', label: t('workbench.scopePlaylist') },
                ]}
                value={compoundScope}
                onValueChange={(s) => void switchCompoundScope(s)}
              />
            )}
          </div>
        </div>
      </AppCard>

      <AppCard className="p-4">
        <div className="mb-2.5 flex flex-wrap items-center gap-2">
          <span className="text-sm font-semibold">{t('workbench.listBarTitle')}</span>
          <span className="text-xs text-[var(--text-2)]">
            {t('workbench.listBarDesc')}
            {customCount > 0 ? t('workbench.listBarCustomized', { count: customCount }) : ''}
          </span>
        </div>
        <DownloadOptionsBar
          value={batchConfig}
          onChange={updateBatchConfig}
          showDeliver
          showTier
          isList
        />
      </AppCard>

      <AppCard className="p-3.5">
        <div className="mb-3 flex flex-wrap items-center justify-between gap-3">
          <div className="flex items-center gap-3">
            <AppCheckbox
              checked={allSelected ? true : someSelected ? 'indeterminate' : false}
              onChange={togglePlaylistSelectAll}
              label={t('workbench.selectAll')}
              size="sm"
            />
            <span className="text-xs text-[var(--text-2)] tabular-nums">
              {t('workbench.selectedSummary', { selected: playlistSelectedIds.size, total: playlistItems.length })}
              {' · '}
              {t('workbench.selectedEstimate', { size: formatApproxBytes(selectedTotalBytes) })}
            </span>
          </div>
          <AppInput
            size="sm"
            value={playlistSearch}
            onChange={setPlaylistSearch}
            placeholder={t('workbench.filterPlaceholder')}
            label={t('workbench.filterLabel')}
            start={<Search className="size-3.5" />}
            className="w-60"
          />
        </div>

        {filteredItems.length === 0 ? (
          <div className="py-10 text-center text-sm text-[var(--text-2)]">
            {playlistItems.length === 0 ? t('workbench.playlistEmpty') : t('workbench.listEmpty')}
          </div>
        ) : (
          <div className="flex max-h-[520px] flex-col divide-y divide-[var(--divider)] overflow-y-auto">
            {filteredItems.map((item) => {
              const checked = playlistSelectedIds.has(item.mediaId)
              const override = itemOverrides[item.mediaId]
              const cfg = override ?? batchConfig
              const media = itemMediaMap[item.mediaId]
              const plan = itemPlanMap[item.mediaId]
              const v = media && plan ? selectedVideo(media, plan) : undefined
              const a = media && plan ? selectedAudio(media, plan)[0] : undefined
              const specLabel = isVideoDeliver(cfg.deliver)
                ? v
                  ? `${v.nominalTier}p`
                  : tierCapLabel(cfg.tier)
                : enumLabel('Deliver', cfg.deliver)
              const estBytes = media && plan
                ? estimatePlanSize(media, plan, cfg)
                : estimateBlind(cfg, item.durationSeconds, null)

              return (
                <div
                  key={item.mediaId}
                  className="flex items-center gap-3 px-2 py-2.5 transition-colors hover:bg-[var(--overlay-hover)]"
                >
                  <AppCheckbox
                    checked={checked}
                    ariaLabel={t('workbench.selectRow', { title: item.title })}
                    onChange={() => togglePlaylistSelect(item.mediaId)}
                    size="sm"
                  />
                  <AppThumbnail src={item.previewThumbnailUrl} width={96} />
                  <div className="min-w-0 flex-1">
                    <div className="truncate text-[13.5px] font-medium text-[var(--text-1)]">{item.title}</div>
                    <div className="mt-0.5 flex flex-wrap items-center gap-2 text-xs text-[var(--text-2)]">
                      {item.durationSeconds && <span className="tabular-nums">{formatClock(item.durationSeconds)}</span>}
                      <span>{specLabel}</span>
                      {a?.audioBitrateKbps && <span>· {Math.round(a.audioBitrateKbps)} kbps</span>}
                      <span className="tabular-nums">· {formatApproxBytes(estBytes)}</span>
                      {override && (
                        <AppQualityBadge badge={{ key: 'custom', text: t('workbench.rowCustomBadge'), tone: 'purple' }} compact />
                      )}
                    </div>
                  </div>
                  <AppButton
                    size="sm"
                    variant="subtle"
                    icon={<SlidersHorizontal className="size-3.5" />}
                    onClick={() => void inspectPlaylistItem(item)}
                  >
                    {t('receipt.compactDetails')}
                  </AppButton>
                </div>
              )
            })}
          </div>
        )}
      </AppCard>

      <DownloadSummaryCard
        config={batchConfig}
        media={null}
        plan={null}
        title={t('workbench.selectedSummary', { selected: playlistSelectedIds.size, total: playlistItems.length })}
        downloadLabel={t('workbench.downloadSelected', { count: playlistSelectedIds.size })}
        busy={enqueueBusy || playlistSelectedIds.size === 0}
        onDownload={handleEnqueueSelected}
        onChangeDir={() => void pickBatchDir()}
        onApplyNoteAction={handleNoteAction}
      />

      <PlaylistItemDrawer />
    </div>
  )
}
