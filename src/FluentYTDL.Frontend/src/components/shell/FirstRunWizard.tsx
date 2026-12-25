import { useRef } from 'react'
import { Folder, Globe, Palette } from 'lucide-react'
import type {
  AppLanguageMode,
  AppSettings,
  AppThemeMode,
  PickFileSystemRequest,
  PickFileSystemResponse,
  UiMaterialKind,
} from '@/contracts/generated'
import { AppButton, AppDialog, AppDialogClose, AppSettingCard, AppSettingGroup, AppTabs } from '@/components/facade'
import { SettingsProvider, useSettingsContext } from '@/components/settings/settingsContext'
import { useI18n } from '@/i18n'
import { enumLabel } from '@/presentation/enums'
import { presentRpcError } from '@/presentation/diagnostics'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'

export function FirstRunWizard() {
  return (
    <SettingsProvider>
      <WelcomeDialog />
    </SettingsProvider>
  )
}

/** The dialog is narrower than the settings page: let a row's text shrink before its control wraps. */
const ROW = '[&>div>div:first-child]:basis-28'

/** Every choice applies at once, so closing the dialog in any way keeps what was picked. */
function WelcomeDialog() {
  const { t } = useI18n()
  const open = useAppStore((s) => s.welcomeWizardOpen)
  const setOpen = useAppStore((s) => s.setWelcomeWizardOpen)
  const completeWelcomeWizard = useAppStore((s) => s.completeWelcomeWizard)
  const defaultDownloadDir = useAppStore((s) => s.defaultDownloadDir)
  const settings = useAppStore((s) => s.settings)
  const material = useSkinStore((s) => s.material)
  const { cardErrors, commitCard, setCardError, clearCardError } = useSettingsContext()

  // Each save sends the whole settings object: one at a time, or quick clicks would undo each other.
  const queue = useRef<Promise<unknown>>(Promise.resolve())
  function save(card: string, mutator: (draft: AppSettings) => AppSettings) {
    queue.current = queue.current.then(() => commitCard(card, mutator))
  }

  async function finish() {
    setOpen(false)
    await queue.current
    try {
      await completeWelcomeWizard()
    } catch (err) {
      console.warn('Failed to record that the welcome dialog was shown:', err)
    }
  }

  const dir = settings?.defaultPreset.outputDirectory || defaultDownloadDir

  async function pickDir() {
    clearCardError('dir')
    try {
      const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
        mode: 'folder',
        title: t('settings.download.pickDirTitle'),
        initialDirectory: dir,
        filter: null,
        defaultFileName: null,
      })
      const path = picked.selectedPath
      if (picked.cancelled || !path) return
      save('dir', (d) => ({ ...d, defaultPreset: { ...d.defaultPreset, outputDirectory: path } }))
    } catch (err) {
      setCardError('dir', presentRpcError(err))
    }
  }

  const skins: { value: UiMaterialKind; title: string; description: string }[] = [
    { value: 'fluent', title: t('liquidGlass.materialFluent'), description: t('wizard.skinFluentDesc') },
    { value: 'liquid_glass', title: t('liquidGlass.materialGlass'), description: t('wizard.skinGlassDesc') },
  ]

  return (
    <AppDialog
      open={open}
      onOpenChange={(next) => {
        if (next) setOpen(true)
        else void finish()
      }}
      className="w-[min(35rem,calc(100vw-2rem))]!"
      title={t('wizard.welcomeTitle')}
      description={t('wizard.step1Desc')}
      footer={
        <AppDialogClose variant="solid" onClick={() => void finish()}>
          {t('wizard.finish')}
        </AppDialogClose>
      }
    >
      {settings && (
        <div className="flex flex-col gap-4 p-1">
          <div role="radiogroup" aria-label={t('liquidGlass.materialTitle')} className="grid grid-cols-2 gap-3">
            {skins.map((s) => (
              <label
                key={s.value}
                className="app-inset cursor-pointer border border-black/10 bg-[var(--card)] dark:border-white/12 p-3 transition-colors duration-150 has-checked:border-[var(--accent)]! has-checked:bg-[var(--accent-soft)] has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-[var(--accent)]"
              >
                <input
                  type="radio"
                  name="welcome-skin"
                  value={s.value}
                  checked={material === s.value}
                  onChange={() => save('skin', (d) => ({ ...d, uiMaterial: s.value }))}
                  className="sr-only"
                />
                <SkinPreview kind={s.value} />
                <span className="mt-2.5 block text-[14px] font-semibold text-[var(--text-1)]">{s.title}</span>
                <span className="block text-[12px] leading-[19px] text-[var(--text-2)]">{s.description}</span>
              </label>
            ))}
          </div>
          {cardErrors.skin && <p className="text-[12px] text-[var(--critical)]">{cardErrors.skin}</p>}

          <AppSettingGroup>
            <AppSettingCard icon={<Palette className="size-4" />} title={t('wizard.step1Theme')} error={cardErrors.theme} className={ROW}>
              <AppTabs<AppThemeMode>
                aria-label={t('wizard.step1Theme')}
                size="sm"
                options={(['system', 'light', 'dark'] as const).map((v) => ({
                  value: v,
                  label: enumLabel('AppThemeMode', v),
                }))}
                value={settings.theme}
                onValueChange={(v) => save('theme', (d) => ({ ...d, theme: v }))}
              />
            </AppSettingCard>

            <AppSettingCard icon={<Globe className="size-4" />} title={t('wizard.step1Lang')} error={cardErrors.lang} className={ROW}>
              <AppTabs<AppLanguageMode>
                aria-label={t('wizard.step1Lang')}
                size="sm"
                options={[
                  { value: 'auto', label: enumLabel('AppLanguageMode', 'auto') },
                  { value: 'zh-CN', label: '简体中文' },
                  { value: 'en-US', label: 'English' },
                ]}
                value={settings.language}
                onValueChange={(v) => save('lang', (d) => ({ ...d, language: v }))}
              />
            </AppSettingCard>

            <AppSettingCard
              icon={<Folder className="size-4" />}
              title={t('wizard.step2Title')}
              description={dir}
              error={cardErrors.dir}
              className={`${ROW} [&_p]:break-all`}
            >
              <AppButton size="sm" onClick={() => void pickDir()}>
                {t('wizard.step2Choose')}
              </AppButton>
            </AppSettingCard>
          </AppSettingGroup>
        </div>
      )}
    </AppDialog>
  )
}

/** A thumbnail of the window in one skin, whichever skin is on. */
function SkinPreview({ kind }: { kind: UiMaterialKind }) {
  const line = 'rounded-full bg-black/15 dark:bg-white/20'
  if (kind === 'fluent') {
    return (
      <span aria-hidden="true" className="flex h-[92px] overflow-hidden rounded-[10px] border border-black/10 bg-[#f3f3f3] dark:border-white/10 dark:bg-[#202020]">
        <span className="flex w-[27%] flex-col gap-1.5 p-2">
          <span className="h-2.5 rounded-[3px] border-l-2 border-[#00838f] bg-black/8 dark:border-[#3fcbd6] dark:bg-white/12" />
          <span className={`h-1 w-4/5 ${line}`} />
          <span className={`h-1 w-3/5 ${line}`} />
          <span className={`mt-auto h-1 w-3/5 ${line}`} />
        </span>
        <span className="flex flex-1 flex-col gap-1.5 rounded-tl-[8px] bg-white p-2.5 dark:bg-[#2b2b2b]">
          <span className={`h-1.5 w-1/3 ${line}`} />
          {[0, 1].map((i) => (
            <span key={i} className="flex flex-1 items-center justify-between rounded-[5px] border border-black/10 px-2 dark:border-white/12">
              <span className={`h-1 w-1/2 ${line}`} />
              <span className="h-2 w-5 rounded-[3px] bg-[#00838f] dark:bg-[#3fcbd6]" />
            </span>
          ))}
        </span>
      </span>
    )
  }
  return (
    <span aria-hidden="true" className="relative flex h-[92px] flex-col gap-1.5 overflow-hidden rounded-[12px] border border-black/10 bg-[#ececf1] p-2.5 dark:border-white/10 dark:bg-[#0c0c0e]">
      <span className={`h-1.5 w-1/4 ${line}`} />
      <span className="flex flex-1 flex-col justify-evenly rounded-[9px] bg-white px-2.5 dark:bg-[#1c1c1e]">
        {['bg-[#007aff]', 'bg-[#ff9500]', 'bg-[#af52de]'].map((c) => (
          <span key={c} className="flex items-center gap-1.5">
            <span className={`size-2.5 rounded-[3px] ${c}`} />
            <span className={`h-1 w-1/2 ${line}`} />
          </span>
        ))}
      </span>
      <span className="absolute inset-x-0 bottom-1.5 mx-auto flex h-5 w-1/2 items-center justify-evenly rounded-full border border-white/70 bg-white/75 shadow-[0_3px_10px_rgba(0,0,0,0.18)] backdrop-blur-[3px] dark:border-white/20 dark:bg-[#3a3a3c]/75">
        <span className="size-1.5 rounded-full bg-[#007aff]" />
        <span className="size-1.5 rounded-full bg-black/30 dark:bg-white/40" />
        <span className="size-1.5 rounded-full bg-black/30 dark:bg-white/40" />
      </span>
    </span>
  )
}
