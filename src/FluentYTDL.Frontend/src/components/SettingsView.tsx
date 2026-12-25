import { useEffect, useRef } from 'react'
import { Bug, Captions, Code2, Download, Globe, Package, SlidersHorizontal, User, type LucideIcon } from 'lucide-react'
import { followGlass } from '@/components/liquid-glass'
import { useI18n } from '@/i18n'
import { useAppStore, type SettingsSection } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { AppTabs } from '@/components/facade'
import { SettingsProvider } from './settings/settingsContext'
import { SettingsAccountSection } from './settings/SettingsAccountSection'
import { SettingsComponentsSection } from './settings/SettingsComponentsSection'
import { SettingsDevSection } from './settings/SettingsDevSection'
import { SettingsDiagSection } from './settings/SettingsDiagSection'
import { SettingsDownloadSection } from './settings/SettingsDownloadSection'
import { SettingsGeneralSection } from './settings/SettingsGeneralSection'
import { SettingsNetworkSection } from './settings/SettingsNetworkSection'
import { SettingsSubsSection } from './settings/SettingsSubsSection'

/** Liquid Glass: each section has a colour, worn by its tile and by the icons of its rows. */
const TILES: Record<SettingsSection, string> = {
  general: '#8e8e93',
  download: '#007aff',
  subs: '#ff9500',
  account: '#34a853',
  network: '#1f9bd1',
  components: '#af52de',
  diag: '#ff3b5c',
  dev: '#5856d6',
}

export function SettingsView() {
  const { t } = useI18n()
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')
  const settingsSection = useAppStore((s) => s.settingsSection)
  const paneDir = useAppStore((s) => s.paneDir)
  const setSettingsSection = useAppStore((s) => s.setSettingsSection)

  // In a narrow window the bar of sections scrolls sideways: keep the chosen one in view.
  const barRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    barRef.current?.querySelector('[aria-selected=true]')?.scrollIntoView({ block: 'nearest', inline: 'center' })
  }, [settingsSection])

  const navOptions: { value: SettingsSection; label: string; icon: LucideIcon }[] = [
    { value: 'general', label: t('settings.sections.general'), icon: SlidersHorizontal },
    { value: 'download', label: t('settings.sections.download'), icon: Download },
    { value: 'subs', label: t('settings.sections.subs'), icon: Captions },
    { value: 'account', label: t('settings.sections.account'), icon: User },
    { value: 'network', label: t('settings.sections.network'), icon: Globe },
    { value: 'components', label: t('settings.sections.components'), icon: Package },
    { value: 'diag', label: t('settings.sections.diag'), icon: Bug },
    { value: 'dev', label: t('settings.sections.dev'), icon: Code2 },
  ]

  function renderSection() {
    switch (settingsSection) {
      case 'download':
        return <SettingsDownloadSection />
      case 'subs':
        return <SettingsSubsSection />
      case 'account':
        return <SettingsAccountSection />
      case 'network':
        return <SettingsNetworkSection />
      case 'components':
        return <SettingsComponentsSection />
      case 'diag':
        return <SettingsDiagSection />
      case 'dev':
        return <SettingsDevSection />
      default:
        return <SettingsGeneralSection />
    }
  }

  const pane = (
    <div
      key={settingsSection}
      onAnimationEnd={(e) => followGlass(e.currentTarget)}
      style={{ ['--tile' as string]: TILES[settingsSection] }}
      className={`min-w-0 flex-1 ${paneDir === 'down' ? 'pane-enter-down' : 'pane-enter-up'}`}
    >
      {renderSection()}
    </div>
  )

  return (
    <SettingsProvider>
      <section className="mx-auto flex w-full max-w-[1120px] flex-col gap-6">
        <h1 className="app-title">{t('settings.title')}</h1>

        {isGlass ? (
          <div className="@container">
          {/* Beside a wide sidebar in a small window the list folds to its tiles, leaving the width to the settings. */}
          <div className="flex items-start gap-8 @max-[820px]:gap-5">
            <div className="sticky top-0 w-[216px] shrink-0 @max-[820px]:w-[60px]">
              <AppTabs<SettingsSection>
                aria-label={t('settings.navLabel')}
                orientation="vertical"
                size="lg"
                options={navOptions.map(({ value, label, icon: Icon }) => ({
                  value,
                  label: <span className="@max-[820px]:sr-only">{label}</span>,
                  icon: (
                    <span title={label} className="app-setting-icon size-7!" style={{ ['--tile' as string]: TILES[value] }}>
                      <Icon />
                    </span>
                  ),
                }))}
                value={settingsSection}
                onValueChange={setSettingsSection}
                className="w-full [&_[role=radio]]:h-11! [&_[role=radio]]:justify-start! [&_[role=radio]]:gap-3! [&_[role=radio]]:px-3!"
              />
            </div>
            {pane}
          </div>
          </div>
        ) : (
          <>
            {/* As in the PyQt edition: one bar of sections over the whole width, staying in view. */}
            <div className="sticky -top-7 z-20 -mx-2 bg-[var(--surface)] px-2 py-2">
              <div ref={barRef} className="overflow-x-auto p-px [scrollbar-width:none]">
                <AppTabs<SettingsSection>
                  aria-label={t('settings.navLabel')}
                  stretch
                  options={navOptions.map(({ value, label }) => ({ value, label }))}
                  value={settingsSection}
                  onValueChange={setSettingsSection}
                  className="min-w-max"
                />
              </div>
            </div>
            {pane}
          </>
        )}
      </section>
    </SettingsProvider>
  )
}
