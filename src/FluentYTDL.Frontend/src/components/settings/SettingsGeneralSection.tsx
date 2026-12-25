import {
  Clipboard,
  Gauge,
  Globe,
  History,
  Layers,
  Monitor,
  MousePointerClick,
  Palette,
  RotateCcw,
  Sparkles,
  Terminal,
  Trash2,
  X,
} from 'lucide-react'
import type {
  AppBackdropKind,
  AppLanguageMode,
  AppThemeMode,
  ClipboardActionMode,
  TaskDeletionPolicy,
  WindowCloseBehavior,
} from '@/contracts/generated'
import type { GlassTempo } from '@/components/liquid-glass'
import { useI18n } from '@/i18n'
import { enumLabel } from '@/presentation/enums'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore, type AmbientModeKind, type NavLayoutKind, type UiMaterialKind } from '@/stores/useSkinStore'
import {
  AppButton,
  AppSelect,
  AppSettingCard,
  AppSlider,
  AppSwitch,
  AppTabs,
  type SelectOption,
} from '@/components/facade'
import { useSettingsContext } from './settingsContext'

export function SettingsGeneralSection() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const desktopShortcutExists = useAppStore((s) => s.desktopShortcutExists)
  const startMenuShortcutExists = useAppStore((s) => s.startMenuShortcutExists)
  const toolsInUserPath = useAppStore((s) => s.toolsInUserPath)

  const skinMaterial = useSkinStore((s) => s.material)
  const navLayout = useSkinStore((s) => s.navLayout)
  const tempo = useSkinStore((s) => s.tempo)
  const ambientMode = useSkinStore((s) => s.ambientMode)
  const setMaterial = useSkinStore((s) => s.setMaterial)
  const setNavLayout = useSkinStore((s) => s.setNavLayout)
  const setTempo = useSkinStore((s) => s.setTempo)
  const setAmbientMode = useSkinStore((s) => s.setAmbientMode)
  const resetSkin = useSkinStore((s) => s.reset)

  const { savedCard, cardErrors, commitCard } = useSettingsContext()

  if (!settings) return null

  const themeOptions: { value: AppThemeMode; label: string }[] = (['system', 'light', 'dark'] as const).map((v) => ({
    value: v,
    label: enumLabel('AppThemeMode', v),
  }))

  const langOptions: SelectOption<AppLanguageMode>[] = [
    { value: 'auto', label: enumLabel('AppLanguageMode', 'auto') },
    { value: 'zh-CN', label: '简体中文' },
    { value: 'en-US', label: 'English' },
  ]

  const materialOptions: { value: UiMaterialKind; label: string }[] = [
    { value: 'fluent', label: t('liquidGlass.materialFluent') },
    { value: 'liquid_glass', label: t('liquidGlass.materialGlass') },
  ]

  const navLayoutOptions: { value: NavLayoutKind; label: string }[] = [
    { value: 'bottom_dock', label: t('liquidGlass.navBottomDock') },
    { value: 'left_rail', label: t('liquidGlass.navLeftRail') },
  ]

  const tempoOptions: { value: GlassTempo; label: string }[] = [
    { value: 'default', label: t('liquidGlass.tempoDefault') },
    { value: 'quick', label: t('liquidGlass.tempoQuick') },
  ]

  const ambientOptions: SelectOption<AmbientModeKind>[] = [
    { value: 'aurora', label: t('liquidGlass.ambients.accent_aurora') },
    { value: 'cover_adaptive', label: t('liquidGlass.ambients.cover_adaptive') },
    { value: 'minimal', label: t('liquidGlass.ambients.minimal') },
  ]

  const backdropOptions: SelectOption<AppBackdropKind>[] = (['mica', 'tabbed', 'acrylic', 'solid'] as const).map((v) => ({
    value: v,
    label: enumLabel('AppBackdropKind', v),
  }))

  const clipActionOptions: SelectOption<ClipboardActionMode>[] = (
    ['prompt', 'quick_download', 'inspect'] as const
  ).map((v) => ({
    value: v,
    label: enumLabel('ClipboardActionMode', v),
  }))

  const closeOptions: SelectOption<WindowCloseBehavior>[] = (['minimize_to_tray', 'exit'] as const).map((v) => ({
    value: v,
    label: enumLabel('WindowCloseBehavior', v),
  }))

  const rmPolicyOptions: SelectOption<TaskDeletionPolicy>[] = (['always_ask', 'keep_files', 'delete_files'] as const).map(
    (v) => ({
      value: v,
      label: enumLabel('TaskDeletionPolicy', v),
    }),
  )

  return (
    <div className="flex flex-col gap-6">
      <div className="flex flex-col gap-2.5">
        <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.general.appearanceGroup')}</h2>

        <AppSettingCard
          icon={<Palette className="size-4" />}
          title={t('settings.general.themeTitle')}
          description={t('settings.general.themeDesc')}
          saved={savedCard === 'theme'}
          error={cardErrors.theme}
        >
          <AppTabs<AppThemeMode>
            aria-label={t('settings.general.themeTitle')}
            options={themeOptions}
            value={settings.theme}
            size="sm"
            onValueChange={(v) => void commitCard('theme', (d) => ({ ...d, theme: v }))}
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Globe className="size-4" />}
          title={t('settings.general.langTitle')}
          description={t('settings.general.langDesc')}
          saved={savedCard === 'lang'}
          error={cardErrors.lang}
        >
          <AppSelect
            hideLabel
            label={t('settings.general.langTitle')}
            options={langOptions}
            value={settings.language}
            onChange={(v) => void commitCard('lang', (d) => ({ ...d, language: v }))}
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Sparkles className="size-4" />}
          title={t('liquidGlass.materialTitle')}
          description={t('liquidGlass.materialDesc')}
        >
          <AppTabs<UiMaterialKind>
            aria-label={t('liquidGlass.materialTitle')}
            variant="accent"
            options={materialOptions}
            value={skinMaterial}
            size="sm"
            onValueChange={setMaterial}
          />
        </AppSettingCard>

        {skinMaterial === 'liquid_glass' ? (
          <div className="flex flex-col gap-2 pl-3 sm:pl-5">
            <AppSettingCard
              icon={<Layers className="size-4" />}
              title={t('liquidGlass.navLayoutTitle')}
              description={t('liquidGlass.navLayoutDesc')}
            >
              <AppTabs<NavLayoutKind>
                aria-label={t('liquidGlass.navLayoutTitle')}
                options={navLayoutOptions}
                value={navLayout}
                size="sm"
                onValueChange={setNavLayout}
              />
            </AppSettingCard>

            <AppSettingCard
              icon={<Gauge className="size-4" />}
              title={t('liquidGlass.tempoTitle')}
              description={t('liquidGlass.tempoDesc')}
            >
              <AppTabs<GlassTempo>
                aria-label={t('liquidGlass.tempoTitle')}
                options={tempoOptions}
                value={tempo}
                size="sm"
                onValueChange={setTempo}
              />
            </AppSettingCard>

            <AppSettingCard
              icon={<Monitor className="size-4" />}
              title={t('liquidGlass.ambientModeTitle')}
              description={t('liquidGlass.ambientModeDesc')}
            >
              <AppSelect
                hideLabel
                label={t('liquidGlass.ambientModeTitle')}
                options={ambientOptions}
                value={ambientMode}
                onChange={setAmbientMode}
              />
            </AppSettingCard>

            <AppSettingCard
              icon={<RotateCcw className="size-4" />}
              title={t('liquidGlass.resetDefaults')}
              description={t('liquidGlass.resetDesc')}
            >
              <AppButton size="sm" icon={<RotateCcw className="size-3.5" />} onClick={resetSkin}>
                {t('common.reset')}
              </AppButton>
            </AppSettingCard>
          </div>
        ) : (
          <AppSettingCard
            icon={<Layers className="size-4" />}
            title={t('settings.general.backdropTitle')}
            description={t('settings.general.backdropDesc')}
            saved={savedCard === 'backdrop'}
            error={cardErrors.backdrop}
          >
            <AppSelect
              hideLabel
              label={t('settings.general.backdropTitle')}
              options={backdropOptions}
              value={settings.backdrop}
              onChange={(v) => void commitCard('backdrop', (d) => ({ ...d, backdrop: v }))}
            />
          </AppSettingCard>
        )}
      </div>

      <div className="flex flex-col gap-2.5">
        <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.general.behaviorGroup')}</h2>

        <AppSettingCard
          icon={<Clipboard className="size-4" />}
          title={t('settings.general.clipboardTitle')}
          description={t('settings.general.clipboardDesc')}
          saved={savedCard === 'clipboard'}
          error={cardErrors.clipboard}
        >
          <AppSwitch
            checked={settings.clipboardMonitorEnabled}
            size="sm"
            onChange={(v) => void commitCard('clipboard', (d) => ({ ...d, clipboardMonitorEnabled: v }))}
          />
        </AppSettingCard>

        {settings.clipboardMonitorEnabled && (
          <div className="pl-3 sm:pl-5">
            <AppSettingCard
              icon={<MousePointerClick className="size-4" />}
              title={t('settings.general.clipboardActionTitle')}
              description={t('settings.general.clipboardActionDesc')}
              saved={savedCard === 'clipAction'}
              error={cardErrors.clipAction}
            >
              <AppSelect
                hideLabel
                label={t('settings.general.clipboardActionTitle')}
                options={clipActionOptions}
                value={settings.clipboardActionMode}
                onChange={(v) => void commitCard('clipAction', (d) => ({ ...d, clipboardActionMode: v }))}
              />
            </AppSettingCard>
          </div>
        )}

        <AppSettingCard
          icon={<X className="size-4" />}
          title={t('settings.general.closeTitle')}
          description={t('settings.general.closeDesc')}
          saved={savedCard === 'close'}
          error={cardErrors.close}
        >
          <AppSelect
            hideLabel
            label={t('settings.general.closeTitle')}
            options={closeOptions}
            value={settings.closeBehavior}
            onChange={(v) => void commitCard('close', (d) => ({ ...d, closeBehavior: v }))}
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Trash2 className="size-4" />}
          title={t('settings.general.rmPolicyTitle')}
          description={t('settings.general.rmPolicyDesc')}
          saved={savedCard === 'rmPolicy'}
          error={cardErrors.rmPolicy}
        >
          <AppSelect
            hideLabel
            label={t('settings.general.rmPolicyTitle')}
            options={rmPolicyOptions}
            value={settings.taskDeletionPolicy}
            onChange={(v) => void commitCard('rmPolicy', (d) => ({ ...d, taskDeletionPolicy: v }))}
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<History className="size-4" />}
          title={t('settings.general.retentionTitle')}
          description={`${t('settings.general.retentionDesc')} (${settings.failedTaskRetentionDays} ${t('settings.general.daysUnit')})`}
          saved={savedCard === 'retention'}
          error={cardErrors.retention}
        >
          <AppSlider
            label={t('settings.general.retentionTitle')}
            hideLabel
            min={1}
            max={90}
            step={1}
            value={settings.failedTaskRetentionDays}
            onChange={(v) => void commitCard('retention', (d) => ({ ...d, failedTaskRetentionDays: v }))}
            size="sm"
            className="w-52"
          />
        </AppSettingCard>
      </div>

      <div className="flex flex-col gap-2.5">
        <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.general.systemGroup')}</h2>

        <AppSettingCard
          icon={<Monitor className="size-4" />}
          title={t('settings.general.desktopShortcutTitle')}
          description={t('settings.general.desktopShortcutDesc')}
          saved={savedCard === 'desktopShortcut'}
          error={cardErrors.desktopShortcut}
        >
          <AppSwitch
            checked={desktopShortcutExists}
            size="sm"
            onChange={(v) => void commitCard('desktopShortcut', (d) => ({ ...d, desktopShortcutEnabled: v }), { desktopShortcutEnabled: v })}
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Monitor className="size-4" />}
          title={t('settings.general.startMenuShortcutTitle')}
          description={t('settings.general.startMenuShortcutDesc')}
          saved={savedCard === 'startMenuShortcut'}
          error={cardErrors.startMenuShortcut}
        >
          <AppSwitch
            checked={startMenuShortcutExists}
            size="sm"
            onChange={(v) => void commitCard('startMenuShortcut', (d) => ({ ...d, startMenuShortcutEnabled: v }), { startMenuShortcutEnabled: v })}
          />
        </AppSettingCard>

        <AppSettingCard
          icon={<Terminal className="size-4" />}
          title={t('settings.general.pathTitle')}
          description={t('settings.general.pathDesc')}
          saved={savedCard === 'userPath'}
          error={cardErrors.userPath}
        >
          <AppSwitch
            checked={toolsInUserPath}
            size="sm"
            onChange={(v) => void commitCard('userPath', (d) => ({ ...d, addToolsToUserPath: v }), { toolsInUserPath: v })}
          />
        </AppSettingCard>
      </div>
    </div>
  )
}
