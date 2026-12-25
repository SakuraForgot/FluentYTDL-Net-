import type { ReactNode } from 'react'
import { Bug, Captions, Code2, Download, Globe, Package, SlidersHorizontal, User } from 'lucide-react'
import { followGlass } from '@/components/liquid-glass'
import { useI18n } from '@/i18n'
import { useAppStore, type SettingsSection } from '@/stores/useAppStore'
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

export function SettingsView() {
  const { t } = useI18n()
  const settingsSection = useAppStore((s) => s.settingsSection)
  const paneDir = useAppStore((s) => s.paneDir)
  const setSettingsSection = useAppStore((s) => s.setSettingsSection)

  const navOptions: { value: SettingsSection; label: string; icon: ReactNode }[] = [
    { value: 'general', label: t('settings.sections.general'), icon: <SlidersHorizontal className="size-4" /> },
    { value: 'download', label: t('settings.sections.download'), icon: <Download className="size-4" /> },
    { value: 'subs', label: t('settings.sections.subs'), icon: <Captions className="size-4" /> },
    { value: 'account', label: t('settings.sections.account'), icon: <User className="size-4" /> },
    { value: 'network', label: t('settings.sections.network'), icon: <Globe className="size-4" /> },
    { value: 'components', label: t('settings.sections.components'), icon: <Package className="size-4" /> },
    { value: 'diag', label: t('settings.sections.diag'), icon: <Bug className="size-4" /> },
    { value: 'dev', label: t('settings.sections.dev'), icon: <Code2 className="size-4" /> },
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

  return (
    <SettingsProvider>
      <section className="mx-auto flex w-full max-w-[1040px] flex-col gap-5">
        <h1 className="text-[24px] font-semibold tracking-tight text-[var(--text-1)]">{t('settings.title')}</h1>

        <div className="flex flex-col items-start gap-6 md:flex-row">
          <div className="w-full shrink-0 md:sticky md:top-2 md:w-[184px]">
            <AppTabs<SettingsSection>
              aria-label={t('settings.navLabel')}
              orientation="vertical"
              size="lg"
              options={navOptions}
              value={settingsSection}
              onValueChange={setSettingsSection}
              className="w-full [&_[role=radio]]:justify-start! [&_[role=radio]]:px-4!"
            />
          </div>

          <div
            key={settingsSection}
            onAnimationEnd={(e) => followGlass(e.currentTarget)}
            className={`min-w-0 flex-1 ${paneDir === 'down' ? 'pane-enter-down' : 'pane-enter-up'}`}
          >
            {renderSection()}
          </div>
        </div>
      </section>
    </SettingsProvider>
  )
}
