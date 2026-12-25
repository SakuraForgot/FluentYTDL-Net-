import { RotateCcw } from 'lucide-react'
import type { PickFileSystemRequest, PickFileSystemResponse } from '@/contracts/generated'
import { cloneConfig } from '@/domain/mediaConfig'
import { maxNominalTier } from '@/domain/mediaFacts'
import { resolvePlanNoteAction } from '@/domain/planActions'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { tierShortName } from '@/presentation/enums'
import { formatClock } from '@/presentation/format'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useWorkbenchStore } from '@/stores/useWorkbenchStore'
import { AppButton, AppDrawer, showToast } from '@/components/facade'
import { MediaConfigPanel } from './MediaConfigPanel'
import { DownloadSummaryCard } from './DownloadSummaryCard'

export function PlaylistItemDrawer() {
  const { t } = useI18n()
  const activeTab = useAppStore((s) => s.activeTab)
  const settings = useAppStore((s) => s.settings)
  const navigateTo = useAppStore((s) => s.navigateTo)

  const mode = useWorkbenchStore((s) => s.mode)
  const item = useWorkbenchStore((s) => s.inspectedItem)
  const itemOverrides = useWorkbenchStore((s) => s.itemOverrides)
  const inspectedMedia = useWorkbenchStore((s) => s.inspectedMedia)
  const inspectedPlan = useWorkbenchStore((s) => s.inspectedPlan)
  const inspectedConfig = useWorkbenchStore((s) => s.inspectedConfig)
  const inspectingLoading = useWorkbenchStore((s) => s.inspectingLoading)
  const updateInspectedConfig = useWorkbenchStore((s) => s.updateInspectedConfig)
  const exitGuestModeAndReinspectDrawer = useWorkbenchStore((s) => s.exitGuestModeAndReinspectDrawer)
  const closeInspectorDrawer = useWorkbenchStore((s) => s.closeInspectorDrawer)
  const applyItemOverride = useWorkbenchStore((s) => s.applyItemOverride)
  const clearItemOverride = useWorkbenchStore((s) => s.clearItemOverride)

  const open = activeTab === 'workbench' && mode === 'list' && Boolean(item)
  const hasOverride = Boolean(item && itemOverrides[item.mediaId])
  const maxTier = maxNominalTier(inspectedMedia)

  async function pickDrawerDir() {
    if (!inspectedConfig) return
    try {
      const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
        mode: 'folder',
        title: t('receipt.pickFolderTitle'),
        initialDirectory: inspectedConfig.outputDir || settings?.defaultPreset.outputDirectory || null,
        filter: null,
        defaultFileName: null,
      })
      if (!picked.cancelled && picked.selectedPath) {
        const next = cloneConfig(inspectedConfig)
        next.outputDir = picked.selectedPath
        await updateInspectedConfig(next)
      }
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    }
  }

  function handleNoteAction(actionCode: string) {
    if (actionCode === 'exit_guest_mode') {
      void exitGuestModeAndReinspectDrawer().catch((err) => showToast(presentRpcError(err), 'critical'))
      return
    }
    if (!inspectedConfig) return
    const res = resolvePlanNoteAction(actionCode, inspectedConfig)
    if (res.nextConfig) {
      void updateInspectedConfig(res.nextConfig)
    } else if (res.settingsSection) {
      navigateTo('settings', res.settingsSection)
    }
  }

  const subtitle = item
    ? [
        item.durationSeconds ? formatClock(item.durationSeconds) : null,
        t('workbench.drawerSubtitle', { index: item.playlistIndex ?? 1 }),
        maxTier ? t('workbench.drawerMaxTier', { tier: tierShortName(maxTier) }) : null,
      ]
        .filter(Boolean)
        .join(' · ')
    : undefined

  return (
    <AppDrawer
      open={open}
      onClose={closeInspectorDrawer}
      title={item?.title ?? t('workbench.drawerTitle')}
      subtitle={subtitle}
      footer={
        <div className="flex items-center justify-between gap-2">
          {hasOverride && item ? (
            <AppButton
              size="sm"
              variant="subtle"
              icon={<RotateCcw className="size-3.5" />}
              onClick={() => void clearItemOverride(item.mediaId)}
            >
              {t('workbench.drawerRestoreList')}
            </AppButton>
          ) : (
            <span className="text-[12px] text-[var(--text-2)]">{t('workbench.drawerScopeNote')}</span>
          )}
          <div className="flex items-center gap-2">
            <AppButton size="sm" variant="subtle" onClick={closeInspectorDrawer}>
              {t('common.cancel')}
            </AppButton>
            <AppButton
              size="sm"
              variant="accent"
              disabled={!inspectedConfig || !inspectedMedia}
              onClick={() => {
                applyItemOverride()
                showToast(t('workbench.drawerAppliedToast'), 'success')
              }}
            >
              {t('workbench.drawerApply')}
            </AppButton>
          </div>
        </div>
      }
    >
      {inspectingLoading || !inspectedConfig || !inspectedMedia ? (
        <div className="space-y-3 py-4">
          <p className="text-[12px] text-[var(--text-2)]">{t('workbench.drawerLoading')}</p>
          <div className="h-9 animate-pulse rounded-xl bg-[var(--muted)]" />
          <div className="h-24 animate-pulse rounded-xl bg-[var(--muted)]" />
          <div className="h-24 animate-pulse rounded-xl bg-[var(--muted)]" />
        </div>
      ) : (
        <div className="flex flex-col gap-4">
          <MediaConfigPanel
            value={inspectedConfig}
            onChange={(next) => void updateInspectedConfig(next)}
            media={inspectedMedia}
            plan={inspectedPlan}
            inDrawer
            onApplyNoteAction={handleNoteAction}
          />
          {item && (
            <DownloadSummaryCard
              inDrawer
              config={inspectedConfig}
              media={inspectedMedia}
              plan={inspectedPlan}
              title={item.title}
              downloadLabel={t('workbench.drawerApply')}
              onDownload={() => {
                applyItemOverride()
                showToast(t('workbench.drawerAppliedToast'), 'success')
              }}
              onChangeDir={() => void pickDrawerDir()}
              onApplyNoteAction={handleNoteAction}
            />
          )}
        </div>
      )}
    </AppDrawer>
  )
}
