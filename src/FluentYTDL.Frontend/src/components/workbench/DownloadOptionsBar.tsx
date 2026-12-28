import { useState } from 'react'
import { Captions, Search } from 'lucide-react'
import type {
  AudioExtractPreset,
  AudioQualityPreference,
  CanonicalMedia,
  ContainerKind,
  CoverOutputFormat,
  ExecutionPlan,
  SubtitleOutputFormat,
} from '@/contracts/generated'
import {
  AUDIO_PRESETS,
  COVER_FORMATS,
  cloneConfig,
  DELIVER_VALUES,
  isVideoDeliver,
  SUB_FORMATS,
  TIER_VALUES,
  VIDEO_CONTAINERS,
  type CoverMode,
  type Deliver,
  type MediaConfig,
  type SubMode,
  type TierChoice,
} from '@/domain/mediaConfig'
import { selectedAudio } from '@/domain/mediaFacts'
import { useI18n } from '@/i18n'
import type { PresentedPlanNote } from '@/presentation/diagnostics'
import { useSkinStore } from '@/stores/useSkinStore'
import { enumLabel, languageName, roleLabel, tierCapLabel } from '@/presentation/enums'
import {
  AppButton,
  AppCheckbox,
  AppInput,
  AppPopover,
  AppPopoverClose,
  AppPopoverContent,
  AppPopoverTrigger,
  AppSelect,
  AppSwitch,
  AppTabs,
  type SelectOption,
} from '@/components/facade'
import { SelectablePillCheck, SubtitleNotesBanner } from './StreamSelectionPrimitives'

const CUSTOM_CHOICE = '__custom__'
const COMMON_SUB_CODES = ['zh-Hans', 'en', 'ja', 'ko', 'zh-Hant']

export function DownloadOptionsBar({
  value,
  onChange,
  media = null,
  plan = null,
  showDeliver = false,
  showTier = false,
  isList = false,
  inDrawer = false,
  subtitleNotes = [],
  onApplyNoteAction,
}: {
  value: MediaConfig
  onChange: (next: MediaConfig) => void
  media?: CanonicalMedia | null
  plan?: ExecutionPlan | null
  showDeliver?: boolean
  showTier?: boolean
  isList?: boolean
  inDrawer?: boolean
  subtitleNotes?: readonly PresentedPlanNote[]
  onApplyNoteAction?: (actionCode: string) => void
}) {
  const { t } = useI18n()
  const skinMaterial = useSkinStore((s) => s.material)
  const [subFilter, setSubFilter] = useState('')

  function patch(mutator: (draft: MediaConfig) => void) {
    const next = cloneConfig(value)
    mutator(next)
    onChange(next)
  }

  const videoMode = isVideoDeliver(value.deliver)
  const resolvedAudios = selectedAudio(media, plan)
  const hasCustomAudio = Boolean(value.audioFormatIds && value.audioFormatIds.length > 0)

  const deliverOptions = DELIVER_VALUES.map((d) => ({
    value: d,
    label: enumLabel('Deliver', d),
  }))

  const tierOptions: SelectOption<string>[] = TIER_VALUES.map((tier) => ({
    value: String(tier),
    label: tierCapLabel(tier),
  }))
  if (value.videoFormatId) {
    tierOptions.unshift({ value: CUSTOM_CHOICE, label: t('options.aq.goProShort') })
  }

  const aqOptions: SelectOption<AudioQualityPreference>[] = [
    { value: 'best', label: t('options.aq.best') },
    { value: 'standard', label: t('options.aq.standard') },
    { value: 'compact', label: t('options.aq.compact') },
  ]

  const alangOptions: SelectOption<string>[] = [
    { value: 'orig', label: t('options.track.origLabel') },
    ...value.preferredAudioLangs.map((code) => ({
      value: code,
      label: t('options.track.prefLangLabel', { lang: languageName(code) }),
    })),
  ]
  if (hasCustomAudio && resolvedAudios.length > 0) {
    const lbl =
      resolvedAudios.length > 1
        ? t('options.track.customMulti', { count: resolvedAudios.length })
        : `${languageName(resolvedAudios[0].languageCode)} (${roleLabel(resolvedAudios[0].role)})`
    alangOptions.unshift({ value: CUSTOM_CHOICE, label: lbl })
  } else if (!alangOptions.some((o) => o.value === value.alang)) {
    alangOptions.push({
      value: value.alang,
      label: t('options.track.prefLangLabel', { lang: languageName(value.alang) }),
    })
  }

  const containerOptions: SelectOption<ContainerKind>[] = VIDEO_CONTAINERS.map((c) => {
    if (c === 'auto' && !isList && plan?.container.resolvedExtension) {
      return {
        value: c,
        label: t('options.container.autoResolved', { ext: plan.container.resolvedExtension.toUpperCase() }),
      }
    }
    return { value: c, label: enumLabel('ContainerKind', c) }
  })

  const audioFmtOptions: SelectOption<AudioExtractPreset>[] = AUDIO_PRESETS.map((a) => ({
    value: a,
    label: enumLabel('AudioExtractPreset', a),
  }))

  const coverOptions: SelectOption<CoverMode>[] = (['embed', 'file', 'both', 'none'] as CoverMode[]).map((m) => ({
    value: m,
    label: enumLabel('CoverMode', m),
  }))

  const coverFmtOptions: SelectOption<CoverOutputFormat>[] = COVER_FORMATS.map((f) => ({
    value: f,
    label: enumLabel('CoverOutputFormat', f),
  }))

  const subModeOptions: SelectOption<SubMode>[] = (['embed', 'file', 'both'] as SubMode[]).map((m) => ({
    value: m,
    label: enumLabel('SubMode', m),
  }))

  const subFmtOptions: SelectOption<SubtitleOutputFormat>[] = SUB_FORMATS.map((f) => ({
    value: f,
    label: enumLabel('SubtitleOutputFormat', f),
  }))

  const subtitleChoices =
    !isList && media
      ? Array.from(
          new Map(
            media.subtitleTracks
              .filter((tr) => tr.sourceKind !== 'auto_translated')
              .map((tr) => [tr.targetLanguage, tr.displayName || languageName(tr.targetLanguage)]),
          ).entries(),
        ).map(([code, name]) => ({ code, name }))
      : COMMON_SUB_CODES.map((code) => ({ code, name: languageName(code) }))

  const subsSummary = !value.subsOn
    ? t('common.off')
    : value.subLangs.length === 0
      ? t('options.subs.noneSelected')
      : t('options.subs.compactOn', {
          count: value.subLangs.length,
          mode: enumLabel('SubMode', value.subMode),
        })

  const showSubsOption = value.deliver !== 'subs' && value.deliver !== 'cover'
  const showMetaOption = value.deliver !== 'subs' && value.deliver !== 'cover'

  const qSub = subFilter.trim().toLowerCase()
  const filteredSubChoices = qSub
    ? subtitleChoices.filter((c) => c.name.toLowerCase().includes(qSub) || c.code.toLowerCase().includes(qSub))
    : subtitleChoices
  const visibleSubtitleNotes = value.subsOn ? subtitleNotes : []
  const allSubsSelected =
    filteredSubChoices.length > 0 && filteredSubChoices.every((c) => value.subLangs.includes(c.code))

  function toggleSubLanguage(code: string) {
    patch((d) => {
      d.subsOn = true
      d.subTrackIds = null
      const set = new Set(d.subLangs)
      if (set.has(code)) set.delete(code)
      else set.add(code)
      d.subLangs = [...set]
    })
  }

  function toggleAllFilteredSubs() {
    patch((d) => {
      d.subsOn = true
      d.subTrackIds = null
      const set = new Set(d.subLangs)
      if (allSubsSelected) {
        for (const item of filteredSubChoices) set.delete(item.code)
      } else {
        for (const item of filteredSubChoices) set.add(item.code)
      }
      d.subLangs = [...set]
    })
  }

  const selectItems: Array<{
    key: string
    label: string
    render: () => React.ReactNode
  }> = []

  if (showTier && videoMode) {
    selectItems.push({
      key: 'tier',
      label: t('options.tier.pill'),
      render: () => (
        <AppSelect
          hideLabel
          label={t('options.tier.title')}
          options={tierOptions}
          value={value.videoFormatId ? CUSTOM_CHOICE : String(value.tier)}
          className="w-full! min-w-0!"
          onChange={(next) => {
            if (next === CUSTOM_CHOICE) return
            patch((d) => {
              d.videoFormatId = null
              d.tier = next === 'best' ? 'best' : (Number(next) as TierChoice)
            })
          }}
        />
      ),
    })
  }

  if (videoMode) {
    selectItems.push({
      key: 'container',
      label: t('options.container.pill'),
      render: () => (
        <AppSelect
          hideLabel
          label={t('options.container.title')}
          options={containerOptions}
          value={value.container}
          className="w-full! min-w-0!"
          onChange={(next) => patch((d) => { d.container = next })}
        />
      ),
    })
  }

  if (value.deliver === 'audio') {
    selectItems.push({
      key: 'audioFmt',
      label: t('options.audioFmt.pill'),
      render: () => (
        <AppSelect
          hideLabel
          label={t('options.audioFmt.title')}
          options={audioFmtOptions}
          value={value.audioFmt}
          className="w-full! min-w-0!"
          onChange={(next) => patch((d) => { d.audioFmt = next })}
        />
      ),
    })
  }

  if (value.deliver === 'video' || (value.deliver === 'audio' && value.audioFmt === 'best_original')) {
    selectItems.push({
      key: 'aq',
      label: t('options.aq.pill'),
      render: () => (
        <AppSelect
          hideLabel
          label={t('options.aq.title')}
          options={aqOptions}
          value={value.aq}
          className="w-full! min-w-0!"
          onChange={(next) =>
            patch((d) => {
              d.aq = next
              d.audioFormatIds = null
            })
          }
        />
      ),
    })
  }

  if (value.deliver === 'video' || value.deliver === 'audio') {
    selectItems.push({
      key: 'track',
      label: t('options.track.pill'),
      render: () => (
        <AppSelect
          hideLabel
          label={t('options.track.title')}
          options={alangOptions}
          value={hasCustomAudio ? CUSTOM_CHOICE : value.alang}
          className="w-full! min-w-0!"
          onChange={(next) => {
            if (next === CUSTOM_CHOICE) return
            patch((d) => {
              d.alang = next
              d.audioFormatIds = null
            })
          }}
        />
      ),
    })
  }

  if (value.deliver !== 'subs' && value.deliver !== 'cover') {
    selectItems.push({
      key: 'cover',
      label: t('options.cover.pill'),
      render: () => (
        <AppSelect
          hideLabel
          label={t('options.cover.title')}
          options={coverOptions}
          value={value.cover}
          className="w-full! min-w-0!"
          onChange={(next) => patch((d) => { d.cover = next })}
        />
      ),
    })
  }

  if (value.deliver === 'cover') {
    selectItems.push({
      key: 'coverFmt',
      label: t('workbench.coverFormatLabel'),
      render: () => (
        <AppSelect
          hideLabel
          label={t('workbench.coverFormatLabel')}
          options={coverFmtOptions}
          value={value.coverFmt}
          className="w-full! min-w-0!"
          onChange={(next) => patch((d) => { d.coverFmt = next })}
        />
      ),
    })
  }

  if (value.deliver === 'subs') {
    selectItems.push(
      {
        key: 'subMode',
        label: t('options.subs.saveMode'),
        render: () => (
          <AppSelect
            hideLabel
            label={t('options.subs.saveMode')}
            options={subModeOptions}
            value={value.subMode}
            className="w-full! min-w-0!"
            onChange={(next) => patch((d) => { d.subMode = next })}
          />
        ),
      },
      {
        key: 'subFmt',
        label: t('options.subs.format'),
        render: () => (
          <AppSelect
            hideLabel
            label={t('options.subs.format')}
            options={subFmtOptions}
            value={value.subFmt}
            className="w-full! min-w-0!"
            onChange={(next) => patch((d) => { d.subFmt = next })}
          />
        ),
      },
    )
  }

  const gridColsClass = inDrawer
    ? 'grid grid-cols-1 gap-2.5 sm:grid-cols-2'
    : selectItems.length >= 5
      ? 'grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-5'
      : selectItems.length === 4
        ? 'grid grid-cols-2 gap-3 lg:grid-cols-4'
        : selectItems.length === 3
          ? 'grid grid-cols-1 gap-3 sm:grid-cols-3'
          : selectItems.length === 2
            ? 'grid grid-cols-1 gap-3 sm:grid-cols-2'
            : 'grid max-w-xs grid-cols-1'
  const showBottomToggles = showSubsOption || showMetaOption || value.deliver === 'audio'

  return (
    <div className="flex flex-col gap-5">
      {showDeliver && (
        <div className="flex flex-wrap items-center gap-2">
          <AppTabs<Deliver>
            aria-label={t('workbench.deliverLabel')}
            options={deliverOptions}
            value={value.deliver}
            size="sm"
            onValueChange={(next) => patch((d) => { d.deliver = next })}
          />
        </div>
      )}

      {selectItems.length > 0 && (
        <div className={gridColsClass}>
          {selectItems.map((item) => (
            <div key={item.key} className="flex min-w-0 flex-col gap-1.5">
              <span className="shrink-0 text-[12px] font-medium text-[var(--text-2)]">{item.label}</span>
              <div className="min-w-0 flex-1">{item.render()}</div>
            </div>
          ))}
        </div>
      )}

      {showBottomToggles && (
        <div className="flex flex-wrap items-center justify-between gap-3 border-t border-black/[0.06] pt-4 dark:border-white/[0.08]">
          <div className="flex flex-wrap items-center gap-2.5">
            {showSubsOption && (
              <div className="inline-flex h-9 items-center gap-2.5">
                <AppSwitch
                  checked={value.subsOn}
                  onChange={(checked) => patch((d) => { d.subsOn = checked })}
                  size="sm"
                />
                <AppPopover from="bottom">
                  <AppPopoverTrigger className="h-7! items-center! justify-center! px-3! text-[14px]! leading-none!">
                    <Captions className="size-3.5" aria-hidden="true" />
                    <span>{t('options.subs.pill')}: {subsSummary}</span>
                    {visibleSubtitleNotes.length > 0 && (
                      <span
                        aria-hidden="true"
                        className={`size-2 shrink-0 rounded-full ${
                          visibleSubtitleNotes.some((n) => n.severity === 'warning' || n.severity === 'blocked')
                            ? 'bg-amber-500'
                            : 'bg-[var(--accent)]'
                        }`}
                      />
                    )}
                  </AppPopoverTrigger>
                  <AppPopoverContent side="top" align="start" className="w-[min(460px,calc(100vw-32px))] p-4">
                    <div className="mb-3 flex items-center justify-between gap-3">
                      <div className="flex items-center gap-2">
                        <span className="text-[14px] font-semibold text-[var(--text-1)]">{t('options.subs.title')}</span>
                        {value.subsOn && value.subLangs.length > 0 && (
                          <span className="inline-flex h-5 min-w-5 items-center justify-center rounded-full bg-[var(--accent-soft)] px-1.5 text-[12px] font-semibold text-[var(--accent-text)] tabular-nums">
                            {value.subLangs.length}
                          </span>
                        )}
                      </div>
                      <AppSwitch
                        checked={value.subsOn}
                        onChange={(checked) => patch((d) => { d.subsOn = checked })}
                        size="sm"
                      />
                    </div>

                    <SubtitleNotesBanner
                      notes={visibleSubtitleNotes}
                      onApplyNoteAction={onApplyNoteAction}
                      className="mb-3"
                    />

                    <div className="flex flex-col gap-3">
                      <div className="grid grid-cols-2 gap-2.5">
                        <div className="flex min-w-0 flex-col gap-1">
                          <span className="text-[12px] font-medium text-[var(--text-2)]">{t('options.subs.saveMode')}</span>
                          <AppSelect
                            hideLabel
                            size="sm"
                            label={t('options.subs.saveMode')}
                            options={subModeOptions}
                            value={value.subMode}
                            className="w-full! min-w-0!"
                            onChange={(next) => patch((d) => { d.subMode = next })}
                          />
                        </div>
                        <div className="flex min-w-0 flex-col gap-1">
                          <span className="text-[12px] font-medium text-[var(--text-2)]">{t('options.subs.format')}</span>
                          <AppSelect
                            hideLabel
                            size="sm"
                            label={t('options.subs.format')}
                            options={subFmtOptions}
                            value={value.subFmt}
                            className="w-full! min-w-0!"
                            onChange={(next) => patch((d) => { d.subFmt = next })}
                          />
                        </div>
                      </div>

                      <div className="flex items-center justify-between gap-3 rounded-xl border border-black/[0.06] bg-black/[0.03] px-3 py-2 dark:border-white/[0.08] dark:bg-white/[0.04]">
                        <span className="text-[12px] font-medium text-[var(--text-1)]">{t('options.subs.useAsr')}</span>
                        <AppSwitch
                          checked={value.subAsr}
                          onChange={(checked) => patch((d) => { d.subAsr = checked })}
                          size="sm"
                        />
                      </div>

                      {subtitleChoices.length > 0 ? (
                        <div className="flex flex-col gap-2">
                          {subtitleChoices.length > 6 && (
                            <div className="flex items-center gap-2">
                              <AppInput
                                size="sm"
                                value={subFilter}
                                onChange={setSubFilter}
                                placeholder={t('workbench.subtitleSearchPlaceholder')}
                                label={t('workbench.subtitleSearchLabel')}
                                start={<Search className="size-3.5" />}
                                className="min-w-0 flex-1"
                              />
                              <AppButton
                                size="sm"
                                variant="subtle"
                                onClick={toggleAllFilteredSubs}
                              >
                                {allSubsSelected ? t('notifications.clearAll') : t('workbench.selectAll')}
                              </AppButton>
                            </div>
                          )}

                          {filteredSubChoices.length === 0 ? (
                            <p className="py-4 text-center text-[12px] text-[var(--text-2)]">{t('workbench.noSubtitlesAvailable')}</p>
                          ) : (
                            <div className="grid max-h-[216px] grid-cols-2 gap-1.5 overflow-y-auto pr-0.5">
                              {filteredSubChoices.map((item) => (
                                <SelectablePillCheck
                                  key={item.code}
                                  checked={value.subLangs.includes(item.code)}
                                  label={item.name}
                                  isGlass={skinMaterial === 'liquid_glass'}
                                  onToggle={() => toggleSubLanguage(item.code)}
                                />
                              ))}
                            </div>
                          )}
                        </div>
                      ) : (
                        <p className="text-[12px] text-[var(--text-2)]">{t('options.subs.noTracksOnVideo')}</p>
                      )}
                    </div>

                    <div className="mt-3 flex items-center justify-between gap-2 border-t border-black/[0.06] pt-2.5 dark:border-white/[0.08]">
                      <span className="truncate text-[12px] text-[var(--text-2)]">{subsSummary}</span>
                      <AppPopoverClose variant="quiet">{t('common.done')}</AppPopoverClose>
                    </div>
                  </AppPopoverContent>
                </AppPopover>
              </div>
            )}
          </div>

          {(showMetaOption || value.deliver === 'audio') && (
            <div className="flex flex-wrap items-center gap-4">
              {showMetaOption && (
                <AppCheckbox
                  checked={value.meta}
                  onChange={(checked) => patch((d) => { d.meta = checked })}
                  label={t('options.meta.title')}
                />
              )}

              {showMetaOption && (
                <AppCheckbox
                  checked={value.chapters}
                  onChange={(checked) => patch((d) => { d.chapters = checked })}
                  label={t('options.chapters.title')}
                />
              )}

              {value.deliver === 'audio' && (
                <div className="flex flex-wrap items-center gap-2">
                  <AppCheckbox
                    checked={value.loudnorm}
                    onChange={(checked) => patch((d) => { d.loudnorm = checked })}
                    label={t('options.audioFmt.loudnorm')}
                  />
                  <span className="text-[12px] text-[var(--text-2)]">{t('options.audioFmt.loudnormDesc')}</span>
                </div>
              )}
            </div>
          )}
        </div>
      )}
    </div>
  )
}
