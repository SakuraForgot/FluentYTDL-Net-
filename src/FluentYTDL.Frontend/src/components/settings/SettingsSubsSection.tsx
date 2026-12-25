import { useState } from 'react'
import { ArrowDown, ArrowUp, AudioLines, Captions, Globe, X } from 'lucide-react'
import type {
  AudioSelectionStrategy,
  SubtitleOutputFormat,
  SubtitleSelectionOverride,
  SubtitleSourcePolicy,
} from '@/contracts/generated'
import { SUB_FORMATS, type SubMode } from '@/domain/mediaConfig'
import { useI18n } from '@/i18n'
import { enumLabel, languageName } from '@/presentation/enums'
import { useAppStore } from '@/stores/useAppStore'
import {
  AppButton,
  AppCheckbox,
  AppDialog,
  AppInput,
  AppSelect,
  AppSettingCard,
  AppSwitch,
  type SelectOption,
} from '@/components/facade'
import { useSettingsContext } from './settingsContext'

const COMMON_SUB_LANGS = ['zh-Hans', 'en', 'ja', 'ko', 'zh-Hant']

export function SettingsSubsSection() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const { savedCard, cardErrors, commitCard } = useSettingsContext()

  const [langOrderOpen, setLangOrderOpen] = useState(false)
  const [draftAudioLangs, setDraftAudioLangs] = useState<string[]>([])
  const [newAudioLang, setNewAudioLang] = useState('')

  if (!settings) return null

  const audioStrategy: AudioSelectionStrategy =
    settings.defaultPreset.audio.state === 'auto' ? settings.defaultPreset.audio.strategy : 'original_first'
  const audioLangs: readonly string[] =
    settings.defaultPreset.audio.state === 'auto' ? settings.defaultPreset.audio.preferredLangs : ['zh-Hans', 'en']

  const audioStrategyOptions: SelectOption<AudioSelectionStrategy>[] = (
    ['original_first', 'language_first', 'original_only'] as const
  ).map((v) => ({
    value: v,
    label: enumLabel('AudioSelectionStrategy', v),
  }))

  const subsEnabled = settings.defaultPreset.subtitles.state !== 'disabled'
  const subDefs = settings.defaultPreset.subtitleDefaults
  const subMode: SubMode = subDefs.embed && subDefs.keepExternal ? 'both' : subDefs.embed ? 'embed' : 'file'

  const subModeOptions: SelectOption<SubMode>[] = (['embed', 'file', 'both'] as const).map((v) => ({
    value: v,
    label: enumLabel('SubMode', v),
  }))

  const subFmtOptions: SelectOption<SubtitleOutputFormat>[] = SUB_FORMATS.map((v) => ({
    value: v,
    label: enumLabel('SubtitleOutputFormat', v),
  }))

  function openLangOrder() {
    setDraftAudioLangs([...audioLangs])
    setNewAudioLang('')
    setLangOrderOpen(true)
  }

  function moveLang(idx: number, delta: -1 | 1) {
    const nextIdx = idx + delta
    if (nextIdx < 0 || nextIdx >= draftAudioLangs.length) return
    const copy = [...draftAudioLangs]
    ;[copy[idx], copy[nextIdx]] = [copy[nextIdx], copy[idx]]
    setDraftAudioLangs(copy)
  }

  function addAudioLang() {
    const code = newAudioLang.trim()
    if (!code) return
    if (!draftAudioLangs.includes(code)) setDraftAudioLangs([...draftAudioLangs, code])
    setNewAudioLang('')
  }

  async function saveLangOrder() {
    const langs = [...draftAudioLangs]
    setLangOrderOpen(false)
    await commitCard('audioLangs', (d) => ({
      ...d,
      defaultPreset: {
        ...d.defaultPreset,
        audio:
          d.defaultPreset.audio.state === 'auto'
            ? { ...d.defaultPreset.audio, preferredLangs: langs }
            : {
                state: 'auto',
                strategy: 'original_first',
                preferredLangs: langs,
                allowDescriptive: false,
                enableMultistreams: false,
                quality: 'best',
              },
      },
    }))
  }

  function updateSubDefaults(mutator: (cur: typeof subDefs) => typeof subDefs, cardKey: string) {
    void commitCard(cardKey, (d) => {
      const nextDefs = mutator(d.defaultPreset.subtitleDefaults)
      const nextSubs: SubtitleSelectionOverride =
        d.defaultPreset.subtitles.state === 'disabled'
          ? { state: 'disabled' }
          : {
              state: 'auto',
              preferredLangs: [...nextDefs.preferredLangs],
              sourcePolicy: nextDefs.sourcePolicy,
              maxLanguages: nextDefs.maxLanguages,
              outputFormat: nextDefs.outputFormat,
              embed: nextDefs.embed,
              keepExternal: nextDefs.keepExternal,
            }
      return {
        ...d,
        defaultPreset: {
          ...d.defaultPreset,
          subtitleDefaults: nextDefs,
          subtitles: nextSubs,
        },
      }
    })
  }

  return (
    <div className="flex flex-col gap-6">
      <div className="flex flex-col gap-2.5">
        <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.subs.audioGroup')}</h2>

        <AppSettingCard
          icon={<AudioLines className="size-4" />}
          title={t('settings.subs.audioStrategyTitle')}
          description={t('settings.subs.audioStrategyDesc')}
          saved={savedCard === 'audioStrat'}
          error={cardErrors.audioStrat}
        >
          <AppSelect
            hideLabel
            label={t('settings.subs.audioStrategyTitle')}
            options={audioStrategyOptions}
            value={audioStrategy}
            onChange={(strategy) =>
              void commitCard('audioStrat', (d) => ({
                ...d,
                defaultPreset: {
                  ...d.defaultPreset,
                  audio:
                    d.defaultPreset.audio.state === 'auto'
                      ? { ...d.defaultPreset.audio, strategy }
                      : {
                          state: 'auto',
                          strategy,
                          preferredLangs: ['zh-Hans', 'en'],
                          allowDescriptive: false,
                          enableMultistreams: false,
                          quality: 'best',
                        },
                },
              }))
            }
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Globe className="size-4" />}
          title={t('settings.subs.audioLangOrderTitle')}
          description={audioLangs.map((c) => languageName(c)).join(' · ')}
          saved={savedCard === 'audioLangs'}
          error={cardErrors.audioLangs}
        >
          <AppButton size="sm" onClick={openLangOrder}>{t('settings.subs.adjustBtn')}</AppButton>
        </AppSettingCard>
      </div>

      <div className="flex flex-col gap-2.5">
        <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.subs.subsGroup')}</h2>

        <AppSettingCard
          icon={<Captions className="size-4" />}
          title={t('settings.subs.subsDefaultTitle')}
          description={t('settings.subs.subsDefaultDesc')}
          saved={savedCard === 'subsDefault'}
          error={cardErrors.subsDefault}
        >
          <AppSwitch
            checked={subsEnabled}
            size="sm"
            onChange={(enabled) =>
              void commitCard('subsDefault', (d) => ({
                ...d,
                defaultPreset: {
                  ...d.defaultPreset,
                  subtitles: enabled
                    ? {
                        state: 'auto',
                        preferredLangs: [...d.defaultPreset.subtitleDefaults.preferredLangs],
                        sourcePolicy: d.defaultPreset.subtitleDefaults.sourcePolicy,
                        maxLanguages: d.defaultPreset.subtitleDefaults.maxLanguages,
                        outputFormat: d.defaultPreset.subtitleDefaults.outputFormat,
                        embed: d.defaultPreset.subtitleDefaults.embed,
                        keepExternal: d.defaultPreset.subtitleDefaults.keepExternal,
                      }
                    : { state: 'disabled' },
                },
              }))
            }
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Globe className="size-4" />}
          title={t('settings.subs.subsLangsTitle')}
          saved={savedCard === 'subLangs'}
          error={cardErrors.subLangs}
          below={
            <div className="flex flex-wrap gap-3">
              {COMMON_SUB_LANGS.map((code) => (
                <AppCheckbox
                  key={code}
                  size="sm"
                  checked={subDefs.preferredLangs.includes(code)}
                  label={languageName(code)}
                  onChange={(checked) =>
                    updateSubDefaults((cur) => {
                      const set = new Set(cur.preferredLangs)
                      if (checked) set.add(code)
                      else set.delete(code)
                      return { ...cur, preferredLangs: [...set] }
                    }, 'subLangs')
                  }
                />
              ))}
            </div>
          }
        />

        <AppSettingCard
          title={t('settings.subs.subsAsrTitle')}
          saved={savedCard === 'subAsr'}
          error={cardErrors.subAsr}
        >
          <AppSwitch
            checked={subDefs.sourcePolicy !== 'manual_only'}
            size="sm"
            onChange={(checked) =>
              updateSubDefaults(
                (cur) => ({ ...cur, sourcePolicy: (checked ? 'manual_and_asr' : 'manual_only') as SubtitleSourcePolicy }),
                'subAsr',
              )
            }
          />
        </AppSettingCard>

        <AppSettingCard
          title={t('settings.subs.subsModeTitle')}
          saved={savedCard === 'subMode'}
          error={cardErrors.subMode}
        >
          <AppSelect
            hideLabel
            label={t('settings.subs.subsModeTitle')}
            options={subModeOptions}
            value={subMode}
            onChange={(mode) =>
              updateSubDefaults(
                (cur) => ({ ...cur, embed: mode !== 'file', keepExternal: mode !== 'embed' }),
                'subMode',
              )
            }
          />
        </AppSettingCard>

        <AppSettingCard
          title={t('settings.subs.subsFmtTitle')}
          saved={savedCard === 'subFmt'}
          error={cardErrors.subFmt}
        >
          <AppSelect
            hideLabel
            label={t('settings.subs.subsFmtTitle')}
            options={subFmtOptions}
            value={subDefs.outputFormat}
            onChange={(outputFormat) => updateSubDefaults((cur) => ({ ...cur, outputFormat }), 'subFmt')}
          />
        </AppSettingCard>
      </div>

      <AppDialog
        open={langOrderOpen}
        onOpenChange={setLangOrderOpen}
        title={t('settings.subs.langOrderDialogTitle')}
        description={t('settings.subs.langOrderDialogDesc')}
        footer={
          <div className="flex justify-end gap-2">
            <AppButton size="sm" variant="subtle" onClick={() => setLangOrderOpen(false)}>
              {t('common.cancel')}
            </AppButton>
            <AppButton size="sm" variant="accent" onClick={() => void saveLangOrder()}>
              {t('common.save')}
            </AppButton>
          </div>
        }
      >
        <div className="flex flex-col gap-3 py-2">
          <div className="flex flex-col gap-1.5">
            {draftAudioLangs.map((code, idx) => (
              <div
                key={code}
                className="flex items-center justify-between gap-2 rounded-xl border border-current/10 bg-current/[0.04] px-3 py-2"
              >
                <span className="text-sm font-medium">{languageName(code)}</span>
                <div className="flex items-center gap-1">
                  <button
                    type="button"
                    aria-label={t('settings.subs.moveUp')}
                    disabled={idx === 0}
                    onClick={() => moveLang(idx, -1)}
                    className="cursor-pointer rounded p-1 hover:bg-current/10 disabled:opacity-35"
                  >
                    <ArrowUp className="size-3.5" />
                  </button>
                  <button
                    type="button"
                    aria-label={t('settings.subs.moveDown')}
                    disabled={idx === draftAudioLangs.length - 1}
                    onClick={() => moveLang(idx, 1)}
                    className="cursor-pointer rounded p-1 hover:bg-current/10 disabled:opacity-35"
                  >
                    <ArrowDown className="size-3.5" />
                  </button>
                  <button
                    type="button"
                    disabled={draftAudioLangs.length <= 1}
                    onClick={() => setDraftAudioLangs(draftAudioLangs.filter((_, i) => i !== idx))}
                    className="cursor-pointer rounded p-1 hover:bg-current/10 disabled:opacity-35"
                  >
                    <X className="size-3.5" />
                  </button>
                </div>
              </div>
            ))}
          </div>

          <div className="flex items-center gap-2">
            <AppInput
              size="sm"
              label={t('settings.subs.addLangLabel')}
              placeholder={t('settings.subs.addLangPlaceholder')}
              value={newAudioLang}
              onChange={setNewAudioLang}
              onEnter={addAudioLang}
              className="flex-1"
            />
            <AppButton size="sm" onClick={addAudioLang}>{t('settings.subs.addLangBtn')}</AppButton>
          </div>
        </div>
      </AppDialog>
    </div>
  )
}
