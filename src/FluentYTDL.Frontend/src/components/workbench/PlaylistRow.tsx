import { memo } from 'react'
import { SlidersHorizontal } from 'lucide-react'
import { AppButton, AppCheckbox, AppQualityBadge, AppThumbnail } from '@/components/facade'
import type { CanonicalMedia, ExecutionPlan, MediaSummary } from '@/contracts/generated'
import { isVideoDeliver, type MediaConfig } from '@/domain/mediaConfig'
import { estimateBlind, estimatePlanSize, selectedAudio, selectedVideo } from '@/domain/mediaFacts'
import { useI18n } from '@/i18n'
import { enumLabel, tierCapLabel } from '@/presentation/enums'
import { formatApproxBytes, formatClock } from '@/presentation/format'
import { useKnownVideosStore } from '@/stores/useKnownVideosStore'
import { useWorkbenchStore } from '@/stores/useWorkbenchStore'

export const PlaylistRow = memo(function PlaylistRow({
  item,
  checked,
  override,
  batchConfig,
  media,
  plan,
}: {
  item: MediaSummary
  checked: boolean
  override: MediaConfig | undefined
  batchConfig: MediaConfig
  media: CanonicalMedia | undefined
  plan: ExecutionPlan | undefined
}) {
  const { t } = useI18n()
  const known = useKnownVideosStore((s) => s.ids.has(item.mediaId))
  const { togglePlaylistSelect, inspectPlaylistItem } = useWorkbenchStore.getState()

  const cfg = override ?? batchConfig
  const v = media && plan ? selectedVideo(media, plan) : undefined
  const a = media && plan ? selectedAudio(media, plan)[0] : undefined
  const spec = isVideoDeliver(cfg.deliver)
    ? v
      ? `${v.nominalTier}p`
      : tierCapLabel(cfg.tier)
    : enumLabel('Deliver', cfg.deliver)
  const bytes =
    media && plan ? estimatePlanSize(media, plan, cfg) : estimateBlind(cfg, item.durationSeconds, null)
  const facts = [
    spec,
    a?.audioBitrateKbps ? `${Math.round(a.audioBitrateKbps)} kbps` : null,
    formatApproxBytes(bytes),
  ].filter(Boolean)

  return (
    <div
      onClick={() => togglePlaylistSelect(item.mediaId)}
      className="app-list-row flex cursor-pointer items-center gap-4 px-4 py-3"
    >
      <span className="flex shrink-0" onClick={(e) => e.stopPropagation()}>
        <AppCheckbox
          checked={checked}
          ariaLabel={t('workbench.selectRow', { title: item.title })}
          onChange={() => togglePlaylistSelect(item.mediaId)}
        />
      </span>
      <AppThumbnail
        src={item.previewThumbnailUrl}
        width={128}
        duration={item.durationSeconds ? formatClock(item.durationSeconds) : null}
      />
      <div className="min-w-0 flex-1">
        <div className="truncate text-[14px] leading-6 font-medium text-[var(--text-1)]" title={item.title}>
          {item.title}
        </div>
        <div className="mt-1.5 flex items-center gap-2 text-[12px] text-[var(--text-2)] tabular-nums">
          <span>{facts.join(' · ')}</span>
          {known && (
            <AppQualityBadge badge={{ key: 'known', text: t('workbench.rowKnownBadge'), tone: 'gray' }} compact />
          )}
          {override && (
            <AppQualityBadge badge={{ key: 'custom', text: t('workbench.rowCustomBadge'), tone: 'purple' }} compact />
          )}
        </div>
      </div>
      <span onClick={(e) => e.stopPropagation()}>
        <AppButton
          size="sm"
          variant="subtle"
          icon={<SlidersHorizontal className="size-3.5" />}
          onClick={() => void inspectPlaylistItem(item)}
        >
          {t('receipt.compactDetails')}
        </AppButton>
      </span>
    </div>
  )
})
