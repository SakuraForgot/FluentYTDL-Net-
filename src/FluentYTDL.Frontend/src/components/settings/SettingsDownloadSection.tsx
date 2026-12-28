import { useEffect, useState } from 'react'
import { CopyCheck, Download, FileText, Film, Folder, Gauge, ListChecks, ListOrdered, SlidersHorizontal, Sparkles, Tags, TriangleAlert } from 'lucide-react'
import type {
  BlindPlaylistExpandPolicy,
  OptionalMetadataKind,
  PickFileSystemRequest,
  PickFileSystemResponse,
  VideoCodecFamily,
} from '@/contracts/generated'
import { applyConfigToDefaults, configFromDefaults, type MediaConfig } from '@/domain/mediaConfig'
import { useI18n } from '@/i18n'
import { enumLabel } from '@/presentation/enums'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import {
  AppButton,
  AppCheckbox,
  AppInput,
  AppSelect,
  AppSettingCard,
  AppSettingGroup,
  AppSwitch,
  type SelectOption,
} from '@/components/facade'
import { DownloadOptionsBar } from '../workbench/DownloadOptionsBar'
import { concurrencyWarning } from '@/presentation/concurrency'
import { SettingsPresets } from './SettingsPresets'
import { useSettingsContext } from './settingsContext'

const FNAME_PRESETS = [
  '%(title)s.%(ext)s',
  '%(uploader)s - %(title)s.%(ext)s',
  '%(upload_date)s - %(title)s.%(ext)s',
] as const

const OPTIONAL_METADATA: readonly OptionalMetadataKind[] = ['description', 'keywords', 'source_link']

type FnamePresetValue = (typeof FNAME_PRESETS)[number] | 'custom'
type FloorValue = 'none' | 1080 | 720 | 480
type CodecChoice = 'auto' | VideoCodecFamily

export function SettingsDownloadSection() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const defaultDownloadDir = useAppStore((s) => s.defaultDownloadDir)
  const { savedCard, cardErrors, commitCard } = useSettingsContext()

  const [customFnameExpanded, setCustomFnameExpanded] = useState(false)
  const [customFnameDraft, setCustomFnameDraft] = useState('')

  useEffect(() => {
    const tpl = settings?.defaultPreset.filenameTemplate
    if (!tpl) return
    setCustomFnameDraft(tpl)
    if (!FNAME_PRESETS.includes(tpl as (typeof FNAME_PRESETS)[number])) {
      setCustomFnameExpanded(true)
    }
  }, [settings?.defaultPreset.filenameTemplate])

  if (!settings) return null

  const tpl = settings.defaultPreset.filenameTemplate || FNAME_PRESETS[0]
  const fnameSelected: FnamePresetValue =
    !customFnameExpanded && FNAME_PRESETS.includes(tpl as (typeof FNAME_PRESETS)[number])
      ? (tpl as (typeof FNAME_PRESETS)[number])
      : 'custom'

  const fnameOptions: SelectOption<FnamePresetValue>[] = [
    { value: FNAME_PRESETS[0], label: t('settings.download.fnamePresetTitle') },
    { value: FNAME_PRESETS[1], label: t('settings.download.fnamePresetChTitle') },
    { value: FNAME_PRESETS[2], label: t('settings.download.fnamePresetDateTitle') },
    { value: 'custom', label: t('settings.download.fnamePresetCustom') },
  ]

  const filenameExample = tpl
    .replace(/%\(uploader\)s/g, 'Arctic Frames')
    .replace(/%\(upload_date\)s/g, '20261002')
    .replace(/%\(title\)s/g, 'Aurora over Lofoten')
    .replace(/%\(id\)s/g, 'Qx7pLm2Lf0A')
    .replace(/%\(ext\)s/g, 'mkv')

  const floorRaw = settings.defaultPreset.minAcceptableNominalTier
  const floorValue: FloorValue = floorRaw === 1080 || floorRaw === 720 || floorRaw === 480 ? floorRaw : 'none'
  const floorOptions: SelectOption<FloorValue>[] = [
    { value: 'none', label: t('settings.download.floorNone') },
    { value: 1080, label: t('settings.download.floorBelow', { tier: 1080 }) },
    { value: 720, label: t('settings.download.floorBelow', { tier: 720 }) },
    { value: 480, label: t('settings.download.floorBelow', { tier: 480 }) },
  ]

  const preferHdr = settings.defaultPreset.video.state === 'auto' ? settings.defaultPreset.video.preferHdr : false
  const preferredCodec: CodecChoice =
    settings.defaultPreset.video.state === 'auto' && settings.defaultPreset.video.preferredCodec
      ? settings.defaultPreset.video.preferredCodec
      : 'auto'

  const codecOptions: SelectOption<CodecChoice>[] = [
    { value: 'auto', label: t('settings.download.codecAuto') },
    ...(['avc1', 'vp9', 'av1', 'hevc'] as const).map((c) => ({
      value: c,
      label: enumLabel('VideoCodecFamily', c),
    })),
  ]

  const blindOptions: SelectOption<BlindPlaylistExpandPolicy>[] = (
    ['auto_within_threshold', 'always_inspect_list', 'always_enqueue_all'] as const
  ).map((v) => ({
    value: v,
    label: enumLabel('BlindPlaylistExpandPolicy', v),
  }))

  const concOptions: SelectOption<number>[] = [1, 2, 3, 4].map((v) => ({ value: v, label: String(v) }))
  const omitted = settings.omittedMetadata ?? []
  const presetBarConfig = configFromDefaults(settings.defaultPreset)

  async function pickDir() {
    const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
      mode: 'folder',
      title: t('settings.download.pickDirTitle'),
      initialDirectory: settings?.defaultPreset.outputDirectory || defaultDownloadDir,
      filter: null,
      defaultFileName: null,
    })
    if (picked.cancelled || !picked.selectedPath) return
    await commitCard('dir', (d) => ({
      ...d,
      defaultPreset: { ...d.defaultPreset, outputDirectory: picked.selectedPath! },
    }))
  }

  return (
    <div className="flex flex-col gap-8">
      <AppSettingGroup>
        <SettingsPresets />
      </AppSettingGroup>

      <AppSettingGroup title={t('settings.download.saveGroup')}>

        <AppSettingCard
          icon={<Folder className="size-4" />}
          title={t('settings.download.dirTitle')}
          description={settings.defaultPreset.outputDirectory || defaultDownloadDir}
          saved={savedCard === 'dir'}
          error={cardErrors.dir}
        >
          <AppButton size="sm" onClick={() => void pickDir()}>
            {t('settings.download.chooseDirBtn')}
          </AppButton>
        </AppSettingCard>

        <AppSettingCard
          icon={<FileText className="size-4" />}
          title={t('settings.download.fnameTitle')}
          description={t('settings.download.fnameDesc', { example: filenameExample })}
          saved={savedCard === 'fname'}
          error={cardErrors.fname}
          below={
            customFnameExpanded ? (
              <div className="flex items-center gap-2">
                <AppInput
                  size="sm"
                  label={t('settings.download.fnameCustomLabel')}
                  placeholder={t('settings.download.fnameCustomPlaceholder')}
                  value={customFnameDraft}
                  onChange={setCustomFnameDraft}
                  onEnter={() => {
                    const trimmed = customFnameDraft.trim()
                    if (!trimmed) return
                    void commitCard('fname', (d) => ({
                      ...d,
                      defaultPreset: { ...d.defaultPreset, filenameTemplate: trimmed },
                    }))
                  }}
                  className="flex-1"
                />
                <AppButton
                  size="sm"
                  variant="accent"
                  onClick={() => {
                    const trimmed = customFnameDraft.trim()
                    if (!trimmed) return
                    void commitCard('fname', (d) => ({
                      ...d,
                      defaultPreset: { ...d.defaultPreset, filenameTemplate: trimmed },
                    }))
                  }}
                >
                  {t('common.apply')}
                </AppButton>
              </div>
            ) : undefined
          }
        >
          <AppSelect
            hideLabel
            label={t('settings.download.fnameTitle')}
            options={fnameOptions}
            value={fnameSelected}
            onChange={(v) => {
              if (v === 'custom') {
                setCustomFnameExpanded(true)
                setCustomFnameDraft(tpl)
                return
              }
              setCustomFnameExpanded(false)
              void commitCard('fname', (d) => ({
                ...d,
                defaultPreset: { ...d.defaultPreset, filenameTemplate: v },
              }))
            }}
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Tags className="size-4" />}
          title={t('settings.download.omitTitle')}
          description={t('settings.download.omitDesc')}
          saved={savedCard === 'omit'}
          error={cardErrors.omit}
        >
          <div className="flex flex-wrap items-center justify-end gap-4">
            {OPTIONAL_METADATA.map((kind) => (
              <AppCheckbox
                key={kind}
                label={enumLabel('OptionalMetadataKind', kind)}
                checked={!omitted.includes(kind)}
                onChange={(write) =>
                  void commitCard('omit', (d) => ({
                    ...d,
                    omittedMetadata: OPTIONAL_METADATA.filter((k) => (k === kind ? !write : omitted.includes(k))),
                  }))
                }
              />
            ))}
          </div>
        </AppSettingCard>
      </AppSettingGroup>

      <AppSettingGroup title={t('settings.download.defaultsGroup')}>

        <AppSettingCard
          icon={<SlidersHorizontal className="size-4" />}
          title={t('settings.download.presetCardTitle')}
          description={t('settings.download.presetCardDesc')}
          saved={savedCard === 'presetBar'}
          error={cardErrors.presetBar}
          below={
            <DownloadOptionsBar
              value={presetBarConfig}
              showDeliver
              showTier
              isList
              onChange={(nextCfg: MediaConfig) =>
                void commitCard('presetBar', (d) => ({
                  ...d,
                  defaultPreset: applyConfigToDefaults(d.defaultPreset, nextCfg),
                }))
              }
            />
          }
        />

        <AppSettingCard
          icon={<Gauge className="size-4" />}
          title={t('settings.download.restrictedTitle')}
          description={t('settings.download.restrictedDesc')}
          saved={savedCard === 'restricted'}
          error={cardErrors.restricted}
        >
          <AppSelect
            hideLabel
            label={t('settings.download.restrictedTitle')}
            options={(['shelve', 'download'] as const).map((v) => ({ value: v, label: enumLabel('RestrictedQualityAction', v) }))}
            value={settings.restrictedQuality}
            onChange={(v) => void commitCard('restricted', (d) => ({ ...d, restrictedQuality: v }))}
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<TriangleAlert className="size-4" />}
          title={t('settings.download.floorTitle')}
          description={t('settings.download.floorDesc')}
          saved={savedCard === 'floor'}
          error={cardErrors.floor}
        >
          <AppSelect
            hideLabel
            label={t('settings.download.floorTitle')}
            options={floorOptions}
            value={floorValue}
            onChange={(v) =>
              void commitCard('floor', (d) => ({
                ...d,
                defaultPreset: { ...d.defaultPreset, minAcceptableNominalTier: v === 'none' ? null : v },
              }))
            }
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Sparkles className="size-4" />}
          title={t('settings.download.hdrTitle')}
          description={t('settings.download.hdrDesc')}
          saved={savedCard === 'hdr'}
          error={cardErrors.hdr}
        >
          <AppSwitch
            checked={preferHdr}
            size="sm"
            onChange={(val) =>
              void commitCard('hdr', (d) => ({
                ...d,
                defaultPreset: {
                  ...d.defaultPreset,
                  video:
                    d.defaultPreset.video.state === 'auto'
                      ? { ...d.defaultPreset.video, preferHdr: val }
                      : { state: 'auto', maxNominalTier: null, preferredCodec: null, preferHdr: val },
                },
              }))
            }
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Film className="size-4" />}
          title={t('settings.download.codecTitle')}
          description={t('settings.download.codecDesc')}
          saved={savedCard === 'codec'}
          error={cardErrors.codec}
        >
          <AppSelect
            hideLabel
            label={t('settings.download.codecTitle')}
            options={codecOptions}
            value={preferredCodec}
            onChange={(val) =>
              void commitCard('codec', (d) => ({
                ...d,
                defaultPreset: {
                  ...d.defaultPreset,
                  video:
                    d.defaultPreset.video.state === 'auto'
                      ? { ...d.defaultPreset.video, preferredCodec: val === 'auto' ? null : val }
                      : { state: 'auto', maxNominalTier: null, preferredCodec: val === 'auto' ? null : val, preferHdr: false },
                },
              }))
            }
          />
        </AppSettingCard>
      </AppSettingGroup>

      <AppSettingGroup title={t('settings.download.playlistGroup')}>

        <AppSettingCard
          icon={<ListChecks className="size-4" />}
          title={t('settings.download.blindTitle')}
          description={t('settings.download.blindDesc', { max: settings.defaultPreset.blindPlaylistExpand.hardMaxItems })}
          saved={savedCard === 'blind'}
          error={cardErrors.blind}
        >
          <AppSelect
            hideLabel
            label={t('settings.download.blindTitle')}
            options={blindOptions}
            value={settings.defaultPreset.blindPlaylistExpand.policy}
            onChange={(v) =>
              void commitCard('blind', (d) => ({
                ...d,
                defaultPreset: {
                  ...d.defaultPreset,
                  blindPlaylistExpand: { ...d.defaultPreset.blindPlaylistExpand, policy: v },
                },
              }))
            }
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<ListOrdered className="size-4" />}
          title={t('settings.download.numberTitle')}
          description={t('settings.download.numberDesc')}
          saved={savedCard === 'number'}
          error={cardErrors.number}
        >
          <AppSwitch
            checked={settings.numberListItems}
            size="sm"
            onChange={(val) => void commitCard('number', (d) => ({ ...d, numberListItems: val }))}
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<CopyCheck className="size-4" />}
          title={t('settings.download.skipKnownTitle')}
          description={t('settings.download.skipKnownDesc')}
          saved={savedCard === 'skipKnown'}
          error={cardErrors.skipKnown}
        >
          <AppSwitch
            checked={settings.skipKnownVideos}
            size="sm"
            onChange={(val) => void commitCard('skipKnown', (d) => ({ ...d, skipKnownVideos: val }))}
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Download className="size-4" />}
          title={t('settings.download.concTitle')}
          description={concurrencyWarning(settings.maxConcurrentDownloads) ?? t('settings.download.concDesc')}
          saved={savedCard === 'conc'}
          error={cardErrors.conc}
        >
          <AppSelect
            hideLabel
            label={t('settings.download.concTitle')}
            options={concOptions}
            value={settings.maxConcurrentDownloads}
            onChange={(v) => void commitCard('conc', (d) => ({ ...d, maxConcurrentDownloads: v }))}
          />
        </AppSettingCard>
      </AppSettingGroup>
    </div>
  )
}
