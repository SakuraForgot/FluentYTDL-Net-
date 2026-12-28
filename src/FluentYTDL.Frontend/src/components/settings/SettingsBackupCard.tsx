// The setting card that saves the settings to a file and reads them back.
import { useState } from 'react'
import { Archive } from 'lucide-react'
import type { PickFileSystemRequest, PickFileSystemResponse, SettingsBackupRequest } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useWorkbenchStore } from '@/stores/useWorkbenchStore'
import { AppButton, AppDialog, AppSettingCard, showToast } from '@/components/facade'
import { useSettingsContext } from './settingsContext'

const CARD = 'settingsBackup'

export function SettingsBackupCard() {
  const { t } = useI18n()
  const { savedCard, cardErrors, flashSaved, setCardError, clearCardError } = useSettingsContext()
  const [restoreFrom, setRestoreFrom] = useState<string | null>(null)

  async function pick(mode: 'save_file' | 'file'): Promise<string | null> {
    const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
      mode,
      title: mode === 'file' ? t('settings.backup.restoreBtn') : t('settings.backup.saveBtn'),
      initialDirectory: null,
      filter: 'JSON (*.json)|*.json',
      defaultFileName: mode === 'file' ? null : 'FluentYTDL-settings.json',
    })
    return picked.cancelled ? null : picked.selectedPath
  }

  async function guarded(action: () => Promise<void>) {
    clearCardError(CARD)
    try {
      await action()
    } catch (err) {
      setCardError(CARD, presentRpcError(err))
    }
  }

  const save = () =>
    guarded(async () => {
      const path = await pick('save_file')
      if (!path) return
      await invokeCommand<SettingsBackupRequest>('settings.backup', { path })
      flashSaved(CARD)
      showToast(t('settings.backup.savedToast', { path }), 'success')
    })

  const restore = (path: string) =>
    guarded(async () => {
      setRestoreFrom(null)
      await useAppStore.getState().runSettingsCommand('settings.restore', { path } satisfies SettingsBackupRequest)
      useWorkbenchStore.getState().resetPresetToDefault()
      flashSaved(CARD)
      showToast(t('settings.backup.restoredToast'), 'success')
    })

  return (
    <AppSettingCard
      icon={<Archive className="size-4" />}
      title={t('settings.backup.title')}
      description={t('settings.backup.desc')}
      saved={savedCard === CARD}
      error={cardErrors[CARD]}
    >
      <AppButton size="sm" onClick={() => void save()}>
        {t('settings.backup.saveBtn')}
      </AppButton>
      <AppButton size="sm" onClick={() => void guarded(async () => setRestoreFrom(await pick('file')))}>
        {t('settings.backup.restoreBtn')}
      </AppButton>
      <AppDialog
        alert
        open={restoreFrom !== null}
        onOpenChange={(open) => !open && setRestoreFrom(null)}
        title={t('settings.backup.confirmTitle')}
        description={t('settings.backup.confirmDesc')}
        footer={
          <div className="flex justify-end gap-2">
            <AppButton size="sm" variant="subtle" onClick={() => setRestoreFrom(null)}>
              {t('common.cancel')}
            </AppButton>
            <AppButton size="sm" variant="accent" onClick={() => restoreFrom && void restore(restoreFrom)}>
              {t('settings.backup.restoreBtn')}
            </AppButton>
          </div>
        }
      />
    </AppSettingCard>
  )
}
