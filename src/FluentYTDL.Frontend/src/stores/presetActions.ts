// Switching, adding, renaming and removing named presets. The host keeps them; this only asks for the change.
import type { ChangeDownloadPresetRequest, DownloadPreset } from '../contracts/generated'
import { showToast } from '../components/facade/notify'
import { t } from '../i18n'
import { presentRpcError } from '../presentation/diagnostics'
import { useAppStore } from './useAppStore'
import { useWorkbenchStore } from './useWorkbenchStore'

/** The first preset has no name until the user gives it one. */
export const presetName = (preset: DownloadPreset): string => preset.name || t('settings.presets.first')

export async function changePreset(request: ChangeDownloadPresetRequest): Promise<boolean> {
  try {
    const before = useAppStore.getState().settings?.activePresetId
    await useAppStore.getState().runSettingsCommand('settings.change_preset', request)
    // Changes made on the download page for one time belong to the preset that was left.
    const switched = useAppStore.getState().settings?.activePresetId !== before
    if (switched && request.action !== 'add') useWorkbenchStore.getState().resetPresetToDefault()
    return true
  } catch (err) {
    showToast(presentRpcError(err), 'critical')
    return false
  }
}
