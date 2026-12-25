import { useMemo, useState } from 'react'
import { ArrowLeft, Search, Square } from 'lucide-react'
import type { ChannelTabKind, PickFileSystemRequest, PickFileSystemResponse } from '@/contracts/generated'
import { cloneConfig } from '@/domain/mediaConfig'
import { estimateBlind, estimatePlanSize } from '@/domain/mediaFacts'
import { resolvePlanNoteAction } from '@/domain/planActions'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { formatApproxBytes } from '@/presentation/format'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useTasksStore } from '@/stores/useTasksStore'
import { filterPlaylistItems, useWorkbenchStore } from '@/stores/useWorkbenchStore'
import {
  AppButton,
  AppCard,
  AppCheckbox,
  AppInfoBar,
  AppInput,
  AppTabs,
  AppThumbnail,
  VirtualRows,
  showToast,
} from '@/components/facade'
import { DownloadOptionsBar } from './DownloadOptionsBar'
import { DownloadSummaryCard } from './DownloadSummaryCard'
import { PlaylistItemDrawer } from './PlaylistItemDrawer'
import { PlaylistRow } from './PlaylistRow'

const playlistKey = (item: { mediaId: string }) => item.mediaId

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
  const setVisibleRange = useWorkbenchStore((s) => s.setVisibleRange)
  const errorText = useWorkbenchStore((s) => s.errorText)
  const togglePlaylistSelectAll = useWorkbenchStore((s) => s.togglePlaylistSelectAll)
  const updateBatchConfig = useWorkbenchStore((s) => s.updateBatchConfig)
  const switchChannelTab = useWorkbenchStore((s) => s.switchChannelTab)
  const switchCompoundScope = useWorkbenchStore((s) => s.switchCompoundScope)
  const cancelPlaylistStream = useWorkbenchStore((s) => s.cancelPlaylistStream)
  const enqueueSelectedListItems = useWorkbenchStore((s) => s.enqueueSelectedListItems)
  const reparseCurrentList = useWorkbenchStore((s) => s.reparseCurrentList)
  const resetWorkspace = useWorkbenchStore((s) => s.resetWorkspace)

  const [enqueueBusy, setEnqueueBusy] = useState(false)

  const filteredItems = useMemo(
    () => filterPlaylistItems(playlistItems, playlistSearch),
    [playlistItems, playlistSearch],
  )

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
    <div className="mx-auto flex w-full max-w-[1120px] flex-1 flex-col gap-5">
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

      {errorText && (
        <AppInfoBar
          tone="critical"
          title={t('workbench.extractFailedTitle')}
          message={errorText}
          actions={
            <AppButton size="sm" onClick={() => void reparseCurrentList()}>
              {t('workbench.reparseNow')}
            </AppButton>
          }
        />
      )}

      <AppCard className="p-5">
        <div className="flex flex-wrap items-center gap-5">
          <AppThumbnail src={heroThumb} width={192} />

          <div className="min-w-0 flex-1 space-y-1.5">
            <h2 className="truncate text-[20px] leading-7 font-semibold text-[var(--text-1)]">{displayTitle}</h2>
            <div className="flex flex-wrap items-center gap-2 text-[12px] text-[var(--text-2)]">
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

      <AppCard className="p-5">
        <div className="mb-4 flex flex-wrap items-center gap-3">
          <span className="text-[14px] font-semibold">{t('workbench.listBarTitle')}</span>
          <span className="text-[12px] text-[var(--text-2)]">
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

      <div className="flex flex-col gap-3">
        <div className="flex flex-wrap items-center justify-between gap-3 px-1">
          <div className="flex items-center gap-3">
            <AppCheckbox
              checked={allSelected ? true : someSelected ? 'indeterminate' : false}
              onChange={togglePlaylistSelectAll}
              label={t('workbench.selectAll')}
            />
            <span className="text-[12px] text-[var(--text-2)] tabular-nums">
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
          <AppCard className="py-14 text-center text-[14px] text-[var(--text-2)]">
            {playlistItems.length === 0 ? t('workbench.playlistEmpty') : t('workbench.listEmpty')}
          </AppCard>
        ) : (
          <div className="app-list-sheet">
          <VirtualRows
            items={filteredItems}
            getKey={playlistKey}
            estimateSize={98}
            onRangeChange={setVisibleRange}
            renderRow={(item) => (
              <PlaylistRow
                item={item}
                checked={playlistSelectedIds.has(item.mediaId)}
                override={itemOverrides[item.mediaId]}
                batchConfig={batchConfig}
                media={itemMediaMap[item.mediaId]}
                plan={itemPlanMap[item.mediaId]}
              />
            )}
          />
          </div>
        )}
      </div>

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
