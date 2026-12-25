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
import { presentBlockedReason } from '@/presentation/diagnostics'
import { audioCodecLabel, enumLabel, languageName, roleLabel } from '@/presentation/enums'
import { formatApproxBytes, formatClock } from '@/presentation/format'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import {
  ActionBar,
  AppActionButton,
  AppCard,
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
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')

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

  const bar = (
    <div className="flex flex-wrap items-center justify-between gap-x-6 gap-y-3">
      <div className="min-w-0 flex-1">
        <div className="flex items-center gap-2 text-[14px] text-[var(--text-1)]">
          <span className="truncate font-semibold">{title}</span>
          <span className="shrink-0 tabular-nums">{sizeDisplay}</span>
        </div>
        <div className="flex min-w-0 items-center gap-2 text-[12px] text-[var(--text-2)]">
          <span className={`shrink-0 ${blocked ? 'text-[var(--critical)]' : ''}`}>
            {[isBlind ? null : resolvedExt, ...compactParts].filter(Boolean).join(' · ') || t('receipt.liveHint')}
          </span>
          <Folder className="ml-2 size-3.5 shrink-0" aria-hidden="true" />
          <span className="min-w-0 truncate" title={outputDir}>
            {outputDir}
          </span>
          <button
            type="button"
            onClick={onChangeDir}
            className="shrink-0 cursor-pointer text-[var(--accent-text)] hover:underline"
          >
            {t('common.change')}
          </button>
        </div>
      </div>

      {/* The drawer's footer already has the button. */}
      {!inDrawer && <AppActionButton
        material="tinted"
        size={isGlass ? 'md' : 'lg'}
        disabled={blocked || busy}
        icon={<Download className="size-4" />}
        pendingLabel={t('common.loading')}
        onAction={() => onDownload()}
      >
        {downloadLabel || t('receipt.download')}
      </AppActionButton>}
    </div>
  )

  if (inDrawer) return bar
  return <ActionBar>{isGlass ? <AppCard variant="glass" blur={12} tint={0.82} className="px-5 py-3">{bar}</AppCard> : bar}</ActionBar>
}
