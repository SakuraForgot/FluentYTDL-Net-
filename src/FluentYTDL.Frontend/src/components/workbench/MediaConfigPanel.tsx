import { useMemo, useState, type ReactNode } from 'react'
import { Film, Maximize2, Search, Terminal, Volume2 } from 'lucide-react'
import type {
  AudioStreamFact,
  CanonicalMedia,
  CoverOutputFormat,
  ExecutionPlan,
  SubtitleOutputFormat,
  ThumbnailCandidate,
  VideoStreamFact,
} from '@/contracts/generated'
import {
  COVER_FORMATS,
  cloneConfig,
  DELIVER_VALUES,
  isVideoDeliver,
  SUB_FORMATS,
  type ConfigMode,
  type Deliver,
  type MediaConfig,
} from '@/domain/mediaConfig'
import {
  audioLanguages,
  coverResolutionTier,
  isUsableCoverCandidate,
  muxedVideoStreams,
  pureVideoStreams,
  selectedAudio,
  selectedCoverCandidate,
  selectedVideo,
  sortedAudioStreams,
  streamSize,
  subtitleGroups,
  tierFacts,
} from '@/domain/mediaFacts'
import { useI18n } from '@/i18n'
import {
  audioStreamBadges,
  tierBadge,
  videoStreamBadges,
  type BadgeTone,
} from '@/presentation/badges'
import { formatCliSpecPreview } from '@/presentation/cliPreview'
import { isSubtitlePlanNote, presentPlanNotes } from '@/presentation/diagnostics'
import { audioCodecLabel, enumLabel, languageName, tierDescription, tierTitle } from '@/presentation/enums'
import { formatApproxBytes, formatBitrate, formatBytes, formatMbps } from '@/presentation/format'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import {
  AppButton,
  AppCard,
  AppDialog,
  AppDialogClose,
  AppInfoBar,
  AppInput,
  AppQualityBadge,
  AppRadioCards,
  AppSelect,
  AppTabs,
  AppThumbnail,
  type RadioCardOption,
  type SelectOption,
} from '@/components/facade'
import { DownloadOptionsBar } from './DownloadOptionsBar'
import { AnimatedCheckIndicator, SelectablePillCheck, SubtitleNotesBanner } from './StreamSelectionPrimitives'

function StreamOptionRow({
  selected,
  multi = false,
  isGlass,
  onClick,
  children,
}: {
  selected: boolean
  multi?: boolean
  isGlass: boolean
  onClick: () => void
  children: ReactNode
}) {
  return (
    <button
      type="button"
      role={multi ? 'checkbox' : 'radio'}
      aria-checked={selected}
      onClick={onClick}
      className={`group flex w-full cursor-pointer items-center gap-3 border px-3 py-2.5 text-left transition-[background-color,border-color,box-shadow] duration-150 focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-[var(--accent)] ${
        isGlass
          ? `rounded-xl ${
              selected
                ? 'border-[#007aff]/55 bg-[#eaf3ff]/92 shadow-[0_3px_12px_rgba(0,122,255,0.10)] dark:border-[#3b9bff]/60 dark:bg-[#0a84ff]/[0.20]'
                : 'border-black/[0.07] bg-white/65 hover:border-black/[0.13] hover:bg-white/92 dark:border-white/[0.08] dark:bg-white/[0.04] dark:hover:bg-white/[0.08]'
            }`
          : `rounded-[6px] ${
              selected
                ? 'border-[var(--accent)]/60 bg-[var(--accent-soft)]'
                : 'border-[var(--stroke)] bg-[var(--card-solid)] hover:bg-[var(--hover)]'
            }`
      }`}
    >
      <AnimatedCheckIndicator checked={selected} shape={multi ? 'square' : 'circle'} isGlass={isGlass} size="sm" />
      {children}
    </button>
  )
}

export function MediaConfigPanel({
  value,
  onChange,
  media,
  plan,
  showOptionsBar = true,
  inDrawer = false,
  onApplyNoteAction,
}: {
  value: MediaConfig
  onChange: (next: MediaConfig) => void
  media: CanonicalMedia
  plan: ExecutionPlan | null
  showOptionsBar?: boolean
  inDrawer?: boolean
  onApplyNoteAction?: (actionCode: string) => void
}) {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const devMode = useAppStore((s) => Boolean(s.settings?.developerMode))
  const skinMaterial = useSkinStore((s) => s.material)
  const isGlass = skinMaterial === 'liquid_glass'

  const [subSearch, setSubSearch] = useState('')
  const [proVideoSubMode, setProVideoSubMode] = useState<'split' | 'muxed'>(() =>
    pureVideoStreams(media).length === 0 && muxedVideoStreams(media).length > 0 ? 'muxed' : 'split',
  )
  const [coverLightboxOpen, setCoverLightboxOpen] = useState(false)

  function patch(mutator: (draft: MediaConfig) => void) {
    const next = cloneConfig(value)
    mutator(next)
    onChange(next)
  }

  const deliverOptions = DELIVER_VALUES.map((d) => ({ value: d, label: enumLabel('Deliver', d) }))
  const modeOptions: { value: ConfigMode; label: string }[] = [
    { value: 'standard', label: t('workbench.modeStandard') },
    { value: 'pro', label: t('workbench.modePro') },
  ]

  const tiers = useMemo(() => tierFacts(media), [media])
  const chosenAudioBytes = useMemo(() => {
    if (value.deliver !== 'video') return 0
    const dur = media.summary.durationSeconds
    return selectedAudio(media, plan).reduce((sum, a) => sum + streamSize(a, dur), 0)
  }, [value.deliver, media, plan])

  const tierCardOptions: RadioCardOption<string>[] = useMemo(() => {
    if (tiers.length === 0) return []
    const top = tiers[0]
    const topTb = tierBadge(top.tier)
    const bestLabel = top.hdr ? `${top.tier}p ${t('quality.hdr')}` : `${top.tier}p`
    const cards: RadioCardOption<string>[] = [
      {
        value: 'best',
        title: t('options.tier.best'),
        description: t('quality.bestDesc', { best: bestLabel }),
        recommendedTag: t('quality.recommended'),
        aside: top.videoBytes > 0 ? formatApproxBytes(top.videoBytes + chosenAudioBytes) : undefined,
        badges: [
          ...(topTb ? [topTb] : []),
          ...(top.hdr ? [{ key: 'hdr', text: 'HDR', tone: 'purple' as BadgeTone }] : []),
          ...(top.fps && top.fps >= 50 ? [{ key: 'fps', text: t('quality.fps', { fps: Math.round(top.fps) }), tone: 'orange' as BadgeTone }] : []),
        ],
      },
    ]
    for (const tf of tiers) {
      const tb = tierBadge(tf.tier)
      cards.push({
        value: String(tf.tier),
        title: tierTitle(tf.tier),
        description: tierDescription(tf.tier),
        aside: tf.videoBytes > 0 ? formatApproxBytes(tf.videoBytes + chosenAudioBytes) : undefined,
        badges: [
          ...(tb ? [tb] : []),
          ...(tf.hdr ? [{ key: 'hdr', text: 'HDR', tone: 'purple' as BadgeTone }] : []),
          ...(tf.fps && tf.fps >= 50 ? [{ key: 'fps', text: t('quality.fps', { fps: Math.round(tf.fps) }), tone: 'orange' as BadgeTone }] : []),
        ],
      })
    }
    return cards
  }, [tiers, chosenAudioBytes, t])

  const audioLangCards: RadioCardOption<string>[] = useMemo(
    () =>
      audioLanguages(media).map((g, i) => {
        const lang = languageName(g.code)
        const best = [...g.streams].sort((a, b) => (b.audioBitrateKbps ?? 0) - (a.audioBitrateKbps ?? 0))[0]
        return {
          value: g.isOriginal ? 'orig' : g.code,
          title: g.isOriginal ? t('options.track.origLangLabel', { lang }) : t('options.track.dubLangLabel', { lang }),
          description: g.isOriginal ? t('options.track.origLangDesc') : t('options.track.dubLangDesc', { lang }),
          recommendedTag: i === 0 ? t('quality.recommended') : undefined,
          aside: best ? `${audioCodecLabel(best.codecFamily)} · ${formatBitrate(best.audioBitrateKbps)}` : undefined,
        }
      }),
    [media, t],
  )

  const pureVideos = useMemo(() => pureVideoStreams(media), [media])
  const muxedVideos = useMemo(() => muxedVideoStreams(media), [media])
  const audiosDesc = useMemo(() => sortedAudioStreams(media), [media])
  const activeVideoId = value.videoFormatId ?? selectedVideo(media, plan)?.formatId ?? null
  const selectedAudioIds = value.audioFormatIds?.length
    ? value.audioFormatIds
    : selectedAudio(media, plan).map((a) => a.formatId)

  const activeVideoList = value.deliver === 'video' && proVideoSubMode === 'muxed' ? muxedVideos : pureVideos
  const hasSplitAudioColumn = value.deliver === 'video' && proVideoSubMode === 'split' && audiosDesc.length > 0

  function toggleAudioStream(formatId: string, multi: boolean) {
    if (!multi) {
      patch((d) => { d.audioFormatIds = [formatId] })
      return
    }
    const cur = [...selectedAudioIds]
    const idx = cur.indexOf(formatId)
    if (idx >= 0) {
      if (cur.length > 1) cur.splice(idx, 1)
    } else {
      cur.push(formatId)
    }
    patch((d) => { d.audioFormatIds = cur })
  }

  function renderVideoStreamCard(v: VideoStreamFact) {
    const active = activeVideoId === v.formatId
    return (
      <StreamOptionRow
        key={v.formatId}
        selected={active}
        isGlass={isGlass}
        onClick={() => patch((d) => { d.videoFormatId = v.formatId })}
      >
        <div className="flex min-w-0 flex-1 flex-wrap items-center gap-1.5">
          <span className="text-[13.5px] font-semibold text-[var(--text-1)] tabular-nums">{v.nominalTier}p</span>
          {v.width > 0 && v.height > 0 && (
            <span className="text-xs text-[var(--text-2)] tabular-nums">{v.width}×{v.height}</span>
          )}
          {videoStreamBadges(v, t, { includeTier: false }).map((b) => (
            <AppQualityBadge key={`${b.key}-${b.text}`} badge={b} compact />
          ))}
        </div>
        <div className="ml-auto flex shrink-0 items-center gap-2 tabular-nums">
          {v.fps ? (
            <span className="rounded-md bg-black/[0.045] px-1.5 py-0.5 text-[11px] font-medium text-[var(--text-2)] dark:bg-white/[0.08]">
              {Math.round(v.fps)}fps
            </span>
          ) : null}
          <span className="text-xs text-[var(--text-2)]">
            {formatMbps(v.videoBitrateKbps ?? v.totalBitrateKbps)}
          </span>
          <span className="min-w-[54px] text-right text-[13px] font-semibold text-[var(--text-1)]">
            {formatBytes(streamSize(v, media.summary.durationSeconds))}
          </span>
        </div>
      </StreamOptionRow>
    )
  }

  function renderAudioStreamCard(a: AudioStreamFact, multi: boolean) {
    const selected = multi
      ? selectedAudioIds.includes(a.formatId)
      : (selectedAudioIds[0] ?? null) === a.formatId
    return (
      <StreamOptionRow
        key={a.formatId}
        selected={selected}
        multi={multi}
        isGlass={isGlass}
        onClick={() => toggleAudioStream(a.formatId, multi)}
      >
        <div className="flex min-w-0 flex-1 flex-wrap items-center gap-1.5">
          <span className="truncate text-[13.5px] font-medium text-[var(--text-1)]">
            {a.displayLanguage || languageName(a.languageCode)}
          </span>
          {audioStreamBadges(a, t).map((b) => (
            <AppQualityBadge key={`${b.key}-${b.text}`} badge={b} compact />
          ))}
        </div>
        <div className="ml-auto flex shrink-0 items-center gap-2.5 tabular-nums">
          <span className="text-xs text-[var(--text-2)]">{formatBitrate(a.audioBitrateKbps)}</span>
          <span className="min-w-[48px] text-right text-[13px] font-semibold text-[var(--text-1)]">
            {formatBytes(streamSize(a, media.summary.durationSeconds))}
          </span>
        </div>
      </StreamOptionRow>
    )
  }

  const allNotes = useMemo(() => presentPlanNotes(plan), [plan])
  const subtitleNotes = useMemo(() => allNotes.filter((n) => isSubtitlePlanNote(n.code)), [allNotes])
  const generalNotes = useMemo(() => allNotes.filter((n) => !isSubtitlePlanNote(n.code)), [allNotes])

  const subGroupData = useMemo(() => {
    const g = subtitleGroups(media)
    const q = subSearch.trim().toLowerCase()
    const filterFn = (list: typeof g.manual) =>
      q ? list.filter((s) => s.displayName.toLowerCase().includes(q) || s.targetLanguage.toLowerCase().includes(q)) : list
    return {
      manual: filterFn(g.manual),
      asr: filterFn(g.asr),
      translated: filterFn(g.translated),
      totalTranslated: g.translated.length,
    }
  }, [media, subSearch])

  const selectedSubIds = value.subTrackIds?.length ? value.subTrackIds : (plan?.subtitles.selectedTrackIds ?? [])
  const subFmtOptions: SelectOption<SubtitleOutputFormat>[] = SUB_FORMATS.map((f) => ({
    value: f,
    label: enumLabel('SubtitleOutputFormat', f),
  }))

  const coverCandidates: ThumbnailCandidate[] = useMemo(() => {
    const usable = media.thumbnails.filter(isUsableCoverCandidate)
    return usable.length > 0 ? usable : [...media.thumbnails]
  }, [media.thumbnails])
  const selectedCover = selectedCoverCandidate(media, plan, value)
  const coverUrl = selectedCover?.url ?? media.summary.previewThumbnailUrl ?? ''
  const coverTier = coverResolutionTier(selectedCover?.width, selectedCover?.height)
  const coverFmtOptions: SelectOption<CoverOutputFormat>[] = COVER_FORMATS.map((f) => ({
    value: f,
    label: enumLabel('CoverOutputFormat', f),
  }))

  function toggleSubTrack(trackId: string, nextChecked: boolean) {
    const cur = [...selectedSubIds]
    const idx = cur.indexOf(trackId)
    if (nextChecked && idx < 0) cur.push(trackId)
    else if (!nextChecked && idx >= 0) cur.splice(idx, 1)
    patch((d) => {
      d.subsOn = true
      d.subTrackIds = cur
    })
  }

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <AppTabs<Deliver>
          aria-label={t('workbench.deliverLabel')}
          options={deliverOptions}
          value={value.deliver}
          onValueChange={(next) => patch((d) => { d.deliver = next })}
        />

        {(isVideoDeliver(value.deliver) || value.deliver === 'audio' || value.deliver === 'cover') && (
          <AppTabs<ConfigMode>
            aria-label={t('workbench.modeLabel')}
            variant="accent"
            options={modeOptions}
            value={value.mode}
            onValueChange={(next) => patch((d) => { d.mode = next })}
          />
        )}
      </div>

      {isVideoDeliver(value.deliver) && value.mode === 'standard' && (
        <AppRadioCards
          label={t('options.tier.title')}
          value={value.videoFormatId ? '' : String(value.tier)}
          options={tierCardOptions}
          onChange={(picked) =>
            patch((d) => {
              d.videoFormatId = null
              d.tier = picked === 'best' ? 'best' : (Number(picked) as MediaConfig['tier'])
            })
          }
        />
      )}

      {isVideoDeliver(value.deliver) && value.mode === 'pro' && (
        <div className="flex flex-col gap-4">
          {value.deliver === 'video' && muxedVideos.length > 0 && (
            <div className="flex flex-wrap items-center gap-3">
              <AppTabs<'split' | 'muxed'>
                aria-label={t('config.proStreamModeLabel')}
                size="sm"
                options={[
                  { value: 'split', label: t('config.proStreamModeSplit', { count: pureVideos.length }) },
                  { value: 'muxed', label: t('config.proStreamModeMuxed', { count: muxedVideos.length }) },
                ]}
                value={proVideoSubMode}
                onValueChange={(m) => {
                  setProVideoSubMode(m)
                  if (m === 'muxed') {
                    patch((d) => {
                      d.audioFormatIds = null
                      if (!d.videoFormatId || !muxedVideos.some((v) => v.formatId === d.videoFormatId)) {
                        d.videoFormatId = muxedVideos[0]?.formatId ?? null
                      }
                    })
                  } else {
                    patch((d) => {
                      if (d.videoFormatId && muxedVideos.some((v) => v.formatId === d.videoFormatId)) {
                        d.videoFormatId = null
                      }
                    })
                  }
                }}
              />
              <span className="text-xs text-[var(--text-2)]">
                {proVideoSubMode === 'muxed' ? t('config.proMuxedHint') : t('config.proSplitHint')}
              </span>
            </div>
          )}

          <div className={!inDrawer && hasSplitAudioColumn ? 'grid grid-cols-1 items-start gap-4 md:grid-cols-[minmax(0,1.15fr)_minmax(0,1fr)]' : 'flex flex-col gap-4'}>
            <AppCard variant="panel" className="flex flex-col gap-2.5 p-3.5">
              <div className="flex items-center justify-between gap-2">
                <div className="flex min-w-0 items-center gap-2">
                  <Film className="size-4 shrink-0 text-[var(--accent-text)]" aria-hidden="true" />
                  <span className="truncate text-sm font-semibold text-[var(--text-1)]">
                    {value.deliver === 'video' && proVideoSubMode === 'muxed'
                      ? t('config.proMuxedStreamsTitle')
                      : t('config.proVideoStreamsTitle')}
                  </span>
                  <span className="shrink-0 rounded-full bg-black/[0.05] px-2 py-0.5 text-[11px] font-medium text-[var(--text-2)] dark:bg-white/[0.08]">
                    {t('config.proSingleTag')}
                  </span>
                </div>
              </div>

              {activeVideoList.length === 0 ? (
                <p className="py-6 text-center text-xs text-[var(--text-2)]">{t('config.proNoMuxedStreams')}</p>
              ) : (
                <div
                  role="radiogroup"
                  aria-label={t('config.proVideoStreamsTitle')}
                  className={
                    hasSplitAudioColumn || inDrawer
                      ? 'flex max-h-[380px] flex-col gap-1.5 overflow-y-auto pr-0.5'
                      : 'grid max-h-[380px] grid-cols-1 gap-2 overflow-y-auto pr-0.5 lg:grid-cols-2'
                  }
                >
                  {activeVideoList.map((v) => renderVideoStreamCard(v))}
                </div>
              )}
            </AppCard>

            {hasSplitAudioColumn && (
              <AppCard variant="panel" className="flex flex-col gap-2.5 p-3.5">
                <div className="flex items-center justify-between gap-2">
                  <div className="flex min-w-0 items-center gap-2">
                    <Volume2 className="size-4 shrink-0 text-[var(--accent-text)]" aria-hidden="true" />
                    <span className="truncate text-sm font-semibold text-[var(--text-1)]">
                      {t('config.proAudioStreamsTitle')}
                    </span>
                    <span className="shrink-0 rounded-full bg-[#007aff]/12 px-2 py-0.5 text-[11px] font-medium text-[#0066d6] dark:bg-[#0a84ff]/20 dark:text-[#66b3ff]">
                      {t('config.proMultiTag')}
                    </span>
                  </div>
                </div>
                <p className="text-[11.5px] text-[var(--text-2)]">{t('workbench.audioMultiHint')}</p>
                <div
                  className="flex max-h-[360px] flex-col gap-1.5 overflow-y-auto pr-0.5"
                  aria-label={t('config.proAudioStreamsTitle')}
                >
                  {audiosDesc.map((a) => renderAudioStreamCard(a, true))}
                </div>
              </AppCard>
            )}
          </div>
        </div>
      )}

      {value.deliver === 'audio' && value.mode === 'standard' && (
        <AppRadioCards
          label={t('options.track.title')}
          value={value.alang}
          options={audioLangCards}
          onChange={(picked) =>
            patch((d) => {
              d.alang = picked
              d.audioFormatIds = null
            })
          }
        />
      )}

      {value.deliver === 'audio' && value.mode === 'pro' && (
        <AppCard variant="panel" className="flex flex-col gap-2.5 p-3.5">
          <div className="flex items-center justify-between gap-2">
            <div className="flex min-w-0 items-center gap-2">
              <Volume2 className="size-4 shrink-0 text-[var(--accent-text)]" aria-hidden="true" />
              <span className="text-sm font-semibold text-[var(--text-1)]">{t('config.proAudioStreamsTitle')}</span>
              <span className="rounded-full bg-black/[0.05] px-2 py-0.5 text-[11px] font-medium text-[var(--text-2)] dark:bg-white/[0.08]">
                {t('config.proSingleTag')}
              </span>
            </div>
          </div>
          <div
            role="radiogroup"
            aria-label={t('config.proAudioStreamsTitle')}
            className={
              inDrawer
                ? 'flex max-h-[380px] flex-col gap-1.5 overflow-y-auto pr-0.5'
                : 'grid max-h-[380px] grid-cols-1 gap-2 overflow-y-auto pr-0.5 lg:grid-cols-2'
            }
          >
            {audiosDesc.map((a) => renderAudioStreamCard(a, false))}
          </div>
        </AppCard>
      )}

      {value.deliver === 'subs' && (
        <AppCard className="p-4">
          <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
            <span className="text-sm font-semibold">{t('workbench.selectSubtitleTitle')}</span>
            <div className="flex flex-wrap items-center gap-2">
              <AppInput
                size="sm"
                value={subSearch}
                onChange={setSubSearch}
                placeholder={t('workbench.subtitleSearchPlaceholder')}
                label={t('workbench.subtitleSearchLabel')}
                start={<Search className="size-3.5" />}
                className="w-48"
              />
              <AppSelect
                hideLabel
                size="sm"
                label={t('workbench.subtitleFormatLabel')}
                options={subFmtOptions}
                value={value.subFmt}
                onChange={(f) => patch((d) => { d.subFmt = f })}
              />
            </div>
          </div>

          <SubtitleNotesBanner notes={subtitleNotes} onApplyNoteAction={onApplyNoteAction} className="mb-3" />

          {media.subtitleTracks.length === 0 ? (
            <p className="text-sm text-[var(--text-2)]">{t('workbench.noSubtitlesAvailable')}</p>
          ) : (
            <div className="flex flex-col gap-3">
              {subGroupData.manual.length > 0 && (
                <div>
                  <div className="mb-1.5 text-xs font-semibold text-[var(--text-2)]">{t('workbench.subtitleGroupManual')}</div>
                  <div className={inDrawer ? 'grid grid-cols-2 gap-1.5' : 'grid grid-cols-2 gap-1.5 sm:grid-cols-3'}>
                    {subGroupData.manual.map((tr) => (
                      <SelectablePillCheck
                        key={tr.trackId}
                        checked={selectedSubIds.includes(tr.trackId)}
                        label={tr.displayName || languageName(tr.targetLanguage)}
                        isGlass={isGlass}
                        onToggle={() => toggleSubTrack(tr.trackId, !selectedSubIds.includes(tr.trackId))}
                      />
                    ))}
                  </div>
                </div>
              )}
              {subGroupData.asr.length > 0 && (
                <div>
                  <div className="mb-1.5 text-xs font-semibold text-[var(--text-2)]">{t('workbench.subtitleGroupAsr')}</div>
                  <div className={inDrawer ? 'grid grid-cols-2 gap-1.5' : 'grid grid-cols-2 gap-1.5 sm:grid-cols-3'}>
                    {subGroupData.asr.map((tr) => (
                      <SelectablePillCheck
                        key={tr.trackId}
                        checked={selectedSubIds.includes(tr.trackId)}
                        label={tr.displayName || languageName(tr.targetLanguage)}
                        isGlass={isGlass}
                        onToggle={() => toggleSubTrack(tr.trackId, !selectedSubIds.includes(tr.trackId))}
                      />
                    ))}
                  </div>
                </div>
              )}
              {subGroupData.totalTranslated > 0 && (
                <p className="text-xs text-[var(--text-2)]">
                  {t('workbench.translatedAvailable', { count: subGroupData.totalTranslated })}
                </p>
              )}
            </div>
          )}
        </AppCard>
      )}

      {value.deliver === 'cover' && (
        <AppCard className="p-4">
          <div className="flex flex-wrap items-start gap-4">
            <button
              type="button"
              onClick={() => coverUrl && setCoverLightboxOpen(true)}
              className="group relative cursor-pointer overflow-hidden rounded-xl border border-[var(--border)]"
            >
              <AppThumbnail src={coverUrl} width={220} />
              <span className="absolute right-2 bottom-2 inline-flex items-center gap-1 rounded-full bg-black/65 px-2 py-0.5 text-[11px] font-medium text-white">
                <Maximize2 className="size-3" />
                {t('workbench.coverZoomBtn')}
              </span>
            </button>

            <div className="min-w-0 flex-1 space-y-2.5">
              <div className="flex flex-wrap items-center gap-2">
                <span className="text-sm font-semibold">{t('workbench.bestCoverTitle')}</span>
                {coverTier && (
                  <AppQualityBadge badge={{ key: 'ctier', text: coverTier, tone: coverTier === '4K' ? 'gold' : 'blue' }} />
                )}
                <span className="text-xs text-[var(--text-2)]">
                  {value.coverCandidateId ? t('workbench.coverManualBadge') : t('workbench.coverAutoBadge')}
                </span>
              </div>
              <p className="text-xs text-[var(--text-2)]">{t('workbench.bestCoverDesc')}</p>

              <div className="flex flex-wrap items-center gap-2">
                <span className="text-xs text-[var(--text-2)]">{t('workbench.coverFormatLabel')}</span>
                <AppSelect
                  hideLabel
                  label={t('workbench.coverFormatLabel')}
                  options={coverFmtOptions}
                  value={value.coverFmt}
                  onChange={(f) => patch((d) => { d.coverFmt = f })}
                />
              </div>

              {value.mode === 'pro' && coverCandidates.length > 0 && (
                <div className="flex flex-wrap gap-2 pt-1">
                  {coverCandidates.map((c) => {
                    const active = selectedCover?.candidateId === c.candidateId
                    return (
                      <button
                        key={c.candidateId}
                        type="button"
                        onClick={() => patch((d) => { d.coverCandidateId = c.candidateId })}
                        className={`cursor-pointer rounded-lg border px-2.5 py-1 text-xs font-medium ${
                          active
                            ? 'border-[var(--accent)] bg-[var(--accent-soft)] text-[var(--accent-text)]'
                            : 'border-[var(--border)] bg-[var(--card-alt)] text-[var(--text-2)]'
                        }`}
                      >
                        {c.width && c.height ? `${c.width}×${c.height}` : c.candidateId}
                      </button>
                    )
                  })}
                </div>
              )}
            </div>
          </div>

          <AppDialog
            open={coverLightboxOpen}
            onOpenChange={setCoverLightboxOpen}
            title={t('workbench.coverLightboxTitle')}
            className="max-w-3xl!"
            footer={<AppDialogClose variant="quiet">{t('common.close')}</AppDialogClose>}
          >
            {coverUrl && (
              <img src={coverUrl} alt={media.summary.title} className="max-h-[65vh] w-full rounded-xl object-contain" />
            )}
          </AppDialog>
        </AppCard>
      )}

      {showOptionsBar && (
        <AppCard className="p-4">
          <DownloadOptionsBar
            value={value}
            onChange={onChange}
            media={media}
            plan={plan}
            inDrawer={inDrawer}
            subtitleNotes={subtitleNotes}
            onApplyNoteAction={onApplyNoteAction}
          />
        </AppCard>
      )}

      {generalNotes.length > 0 && (
        <div className="flex flex-col gap-2">
          {generalNotes.map((n) => (
            <AppInfoBar
              key={n.id}
              compact
              tone={n.severity === 'blocked' || n.severity === 'restricted' ? 'critical' : n.severity === 'warning' ? 'caution' : 'info'}
              title={n.title}
              message={n.body}
              actions={
                n.actionCode && n.actionLabel && onApplyNoteAction ? (
                  <AppButton size="sm" onClick={() => onApplyNoteAction(n.actionCode!)}>
                    {n.actionLabel}
                  </AppButton>
                ) : undefined
              }
            />
          ))}
        </div>
      )}

      {devMode && plan?.cliSpec && (
        <AppCard className="p-3.5">
          <div className="mb-1.5 flex items-center gap-1.5 text-xs font-semibold text-[var(--text-2)]">
            <Terminal className="size-3.5" aria-hidden="true" />
            <span>yt-dlp CLI</span>
          </div>
          <pre className="overflow-x-auto rounded-lg bg-black/5 p-2.5 font-mono text-[11px] leading-relaxed text-[var(--text-1)] dark:bg-white/5">
            {formatCliSpecPreview(plan.cliSpec, {
              url: media.summary.canonicalUrl,
              outputDir: value.outputDir || settings?.defaultPreset.outputDirectory || '',
              filenameTemplate: settings?.defaultPreset.filenameTemplate,
              fragments: settings?.concurrentFragments,
            })}
          </pre>
        </AppCard>
      )}
    </div>
  )
}
