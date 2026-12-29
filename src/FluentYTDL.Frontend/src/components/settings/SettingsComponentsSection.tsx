// The components page: the app itself, component updates, download routes, and data of the old version.
import { useState } from 'react'
import { GitBranch } from 'lucide-react'
import type { AppUpdateChannelKind, ImportLegacyDataRequest, LegacyImportResult } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { enumLabel } from '@/presentation/enums'
import { presentLegacyImport } from '@/presentation/legacyImport'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useTasksStore } from '@/stores/useTasksStore'
import {
  AppButton,
  AppDialog,
  AppInput,
  AppSelect,
  AppSettingCard,
  AppSettingGroup,
  showToast,
  type SelectOption,
} from '@/components/facade'
import { useSettingsContext } from './settingsContext'
import { AppUpdateCard } from './AppUpdateCard'
import { SettingsDownloadRoutes } from './SettingsDownloadRoutes'
import { ToolUpdateList } from './ToolUpdateList'

export function SettingsComponentsSection() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const appVersion = useAppStore((s) => s.appVersion)
  const bootstrap = useAppStore((s) => s.bootstrap)
  const refreshTasks = useTasksStore((s) => s.refreshTasks)

  const { savedCard, cardErrors, commitCard } = useSettingsContext()

  const [legacyOpen, setLegacyOpen] = useState(false)
  const [legacyConfigPath, setLegacyConfigPath] = useState('')
  const [legacyDbPath, setLegacyDbPath] = useState('')

  if (!settings) return null

  const appChannelOptions: SelectOption<AppUpdateChannelKind>[] = (['stable', 'pre'] as const).map((v) => ({
    value: v,
    label: enumLabel('AppUpdateChannelKind', v),
  }))

  // Otherwise someone with a preview would wait for the next one in vain.
  const previewOnStable = appVersion.includes('-') && settings.appUpdateChannel === 'stable'

  return (
    <div className="flex flex-col gap-8">
      <AppSettingGroup title={t('settings.components.appGroup')}>
        <AppUpdateCard />

        <AppSettingCard
          icon={<GitBranch className="size-4" />}
          title={t('settings.components.appChannelTitle')}
          description={t(previewOnStable ? 'settings.components.appChannelPreviewDesc' : 'settings.components.appChannelDesc')}
          saved={savedCard === 'appChan'}
          error={cardErrors.appChan}
        >
          <AppSelect
            hideLabel
            label={t('settings.components.appChannelTitle')}
            options={appChannelOptions}
            value={settings.appUpdateChannel}
            onChange={(v) => void commitCard('appChan', (d) => ({ ...d, appUpdateChannel: v }))}
          />
        </AppSettingCard>
      </AppSettingGroup>

      <ToolUpdateList />
      <SettingsDownloadRoutes />

      <AppSettingGroup title={t('settings.components.legacyGroup')}>
        <AppSettingCard
          title={t('settings.components.legacyTitle')}
          description={t('settings.components.legacyDesc')}
        >
          <AppButton size="sm" onClick={() => setLegacyOpen(true)}>{t('settings.components.legacyBtn')}</AppButton>
        </AppSettingCard>
      </AppSettingGroup>

      <AppDialog
        open={legacyOpen}
        onOpenChange={setLegacyOpen}
        title={t('settings.components.legacyDialogTitle')}
        description={t('settings.components.legacyDialogDesc')}
        footer={
          <div className="flex justify-end gap-2">
            <AppButton size="sm" variant="subtle" onClick={() => setLegacyOpen(false)}>
              {t('common.cancel')}
            </AppButton>
            <AppButton
              size="sm"
              variant="accent"
              disabled={!legacyConfigPath.trim() && !legacyDbPath.trim()}
              onClick={async () => {
                try {
                  const res = await invokeCommand<ImportLegacyDataRequest, LegacyImportResult>('legacy.import', {
                    configJsonPath: legacyConfigPath.trim() || null,
                    legacyDbPath: legacyDbPath.trim() || null,
                  })
                  await bootstrap()
                  await refreshTasks()
                  setLegacyOpen(false)
                  showToast(presentLegacyImport(res, legacyDbPath.trim() !== ''), 'success')
                } catch (err) {
                  showToast(presentRpcError(err), 'critical')
                }
              }}
            >
              {t('settings.components.legacyRunBtn')}
            </AppButton>
          </div>
        }
      >
        <div className="flex flex-col gap-3 py-2">
          <AppInput
            size="sm"
            label={t('settings.components.legacyConfigPath')}
            placeholder={t('settings.components.legacyConfigPath')}
            value={legacyConfigPath}
            onChange={setLegacyConfigPath}
            className="w-full"
          />
          <AppInput
            size="sm"
            label={t('settings.components.legacyDbPath')}
            placeholder={t('settings.components.legacyDbPath')}
            value={legacyDbPath}
            onChange={setLegacyDbPath}
            className="w-full"
          />
        </div>
      </AppDialog>
    </div>
  )
}
