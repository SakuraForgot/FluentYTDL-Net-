import { Download, Folder } from 'lucide-react'
import type { CanonicalMedia, ExecutionPlan } from '@/contracts/generated'
import { isVideoDeliver, type MediaConfig } from '@/domain/mediaConfig'
import {
  coverResolutionTier,
  estimatePlanSize,
  selectedAudio,
  selectedCoverCandidate,
  selectedVideo,
} from '@/domain/mediaFacts'
import { useI18n } from '@/i18n'
import type { QualityBadgeSpec } from '@/presentation/badges'
import { presentBlockedReason } from '@/presentation/diagnostics'
import { audioCodecLabel, enumLabel, languageName, roleLabel } from '@/presentation/enums'
import { formatApproxBytes, formatClock } from '@/presentation/format'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import {
  AppActionButton,
  AppCard,
  AppQualityBadge,
} from '@/components/facade'

export function DownloadSummaryCard({
  config,
  media,
  plan,
  title,
  downloadLabel,
  busy = false,
  inDrawer = false,
  onDownload,
  onChangeDir,
}: {
  config: MediaConfig
  media: CanonicalMedia | null
  plan: ExecutionPlan | null
  title: string
  downloadLabel?: string
  busy?: boolean
  inDrawer?: boolean
  onDownload: () => Promise<unknown> | void
  onChangeDir: () => void
  onApplyNoteAction?: (actionCode: string) => void
}) {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const defaultDownloadDir = useAppStore((s) => s.defaultDownloadDir)
  const skinMaterial = useSkinStore((s) => s.material)
  const navLayout = useSkinStore((s) => s.navLayout)

  const isBlind = plan?.factsState === 'deferred_blind_preset' || !media
  const blocked = Boolean(plan && !plan.isExecutable)

  let resolvedExt = (plan?.container.resolvedExtension ?? 'mkv').toUpperCase()
  if (config.deliver === 'cover') {
    const thumb = selectedCoverCandidate(media, plan, config)
    const fmt = plan?.cover.outputFormat ?? config.coverFmt
    resolvedExt = (fmt === 'original' ? (thumb?.ext ?? 'jpg') : fmt).toUpperCase()
  }

  const estSize = estimatePlanSize(media, plan, config)
  const sizeDisplay = blocked
    ? t('receipt.blockedSize')
    : isBlind
      ? t('receipt.blindSize')
      : estSize > 0
        ? formatApproxBytes(estSize)
        : t('receipt.blockedSize')

  const extBadgeTone: QualityBadgeSpec['tone'] = blocked
    ? 'red'
    : config.deliver === 'audio'
      ? 'green'
      : config.deliver === 'subs'
        ? 'purple'
        : config.deliver === 'cover'
          ? 'gold'
          : 'blue'

  const compactParts: string[] = []
  if (blocked && plan?.blockedReasonCode) {
    compactParts.push(presentBlockedReason(plan.blockedReasonCode))
  } else if (isBlind) {
    compactParts.push(t('receipt.blindHeadline'))
  } else if (isVideoDeliver(config.deliver)) {
    const v = selectedVideo(media, plan)
    const auds = selectedAudio(media, plan)
    if (v) {
      const fps = v.fps && v.fps > 30 ? ` ${Math.round(v.fps)}fps` : ''
      compactParts.push(`${v.nominalTier}p${fps}`)
    } else {
      compactParts.push(t('receipt.videoAutoSpec'))
    }
    if (config.deliver === 'vonly') {
      compactParts.push(t('receipt.noSound'))
    } else if (v?.hasBundledAudio) {
      compactParts.push(t('config.proMuxedTag'))
    } else if (auds.length > 1) {
      compactParts.push(t('summary.multiTrackCount', { count: auds.length }))
    } else if (auds[0]) {
      const a = auds[0]
      const codec = audioCodecLabel(a.codecFamily)
      const kbps = a.audioBitrateKbps ? `${Math.round(a.audioBitrateKbps)} kbps` : ''
      compactParts.push(kbps ? `${codec} ${kbps}` : codec)
    }
    const subCount = plan?.subtitles.selectedTrackIds.length ?? 0
    if (config.subsOn && subCount > 0 && !config.clip.on) {
      compactParts.push(t('receipt.extraSubtitles', { count: subCount }))
    }
    if (config.clip.on && config.clip.end > config.clip.start) {
      compactParts.push(`${formatClock(config.clip.start)}–${formatClock(config.clip.end)}`)
    }
  } else if (config.deliver === 'audio') {
    const a = selectedAudio(media, plan)[0]
    if (config.audioFmt === 'best_original' && a) {
      compactParts.push(`${audioCodecLabel(a.codecFamily)} ${Math.round(a.audioBitrateKbps ?? 160)} kbps`)
      compactParts.push(`${languageName(a.languageCode)} (${roleLabel(a.role)})`)
    } else {
      compactParts.push(enumLabel('AudioExtractPreset', config.audioFmt))
    }
    if (config.loudnorm) compactParts.push(t('options.audioFmt.loudnorm'))
  } else if (config.deliver === 'subs') {
    const subCount = plan?.subtitles.selectedTrackIds.length ?? 0
    compactParts.push(
      t('receipt.compactSpecSubs', {
        count: subCount,
        format: enumLabel('SubtitleOutputFormat', config.subFmt),
      }),
    )
  } else {
    const thumb = selectedCoverCandidate(media, plan, config)
    const tier = coverResolutionTier(thumb?.width, thumb?.height)
    compactParts.push(tier ? `${tier} ${thumb?.width}×${thumb?.height}` : t('receipt.headlineCover'))
  }

  const outputDir = config.outputDir || settings?.defaultPreset.outputDirectory || defaultDownloadDir
  const isBottomDock = !inDrawer && skinMaterial === 'liquid_glass' && navLayout === 'bottom_dock'
  const stickyDockClass = inDrawer
    ? 'w-full'
    : `sticky bottom-0 z-30 mt-auto w-full pt-1`

  return (
    <div className={stickyDockClass} data-bottom-dock={isBottomDock ? 'true' : undefined}>
      <AppCard
        variant="glass"
        blur={inDrawer ? 8 : 12}
        tint={inDrawer ? 0.78 : 0.88}
        className="p-4 shadow-[var(--shadow-dock,var(--shadow-flyout))]"
      >
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div className="min-w-0 flex-1">
            <div className="flex flex-wrap items-center gap-2">
              <AppQualityBadge badge={{ key: 'ext', text: resolvedExt, tone: extBadgeTone }} />
              <span className="truncate text-[14px] font-semibold text-[var(--text-1)]">{title}</span>
              <span className="text-[13px] font-medium text-[var(--text-2)] tabular-nums">· {sizeDisplay}</span>
            </div>

            <div className="mt-1 flex flex-wrap items-center gap-x-3 gap-y-1 text-[12px] text-[var(--text-2)]">
              <span>{compactParts.join(' · ') || t('receipt.liveHint')}</span>
              <span className="inline-flex items-center gap-1.5">
                <Folder className="size-3.5 shrink-0" aria-hidden="true" />
                <span className="max-w-[420px] truncate sm:max-w-[520px]" title={outputDir}>
                  {t('receipt.saveTo')}: {outputDir}
                </span>
                <button
                  type="button"
                  onClick={onChangeDir}
                  className="cursor-pointer font-medium text-[var(--accent-text)] hover:underline"
                >
                  {t('common.change')}
                </button>
              </span>
            </div>
          </div>

          <AppActionButton
            material="tinted"
            size="md"
            disabled={blocked || busy}
            icon={<Download className="size-4" />}
            pendingLabel={t('common.loading')}
            onAction={() => onDownload()}
          >
            {downloadLabel || t('receipt.download')}
          </AppActionButton>
        </div>
      </AppCard>
    </div>
  )
}
