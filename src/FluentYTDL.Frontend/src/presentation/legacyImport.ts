import type { LegacyImportResult } from '../contracts/generated'
import { t } from '../i18n'

export function presentLegacyImport(result: LegacyImportResult, withTasks: boolean): string {
  const parts: string[] = []
  if (result.importedSettings) parts.push(t('settings.components.legacySettingsDone'))
  if (withTasks) parts.push(t('settings.components.legacyResultToast', { tasks: result.importedTaskCount }))
  if (result.skippedTaskCount > 0) parts.push(t('settings.components.legacySkipped', { tasks: result.skippedTaskCount }))
  return parts.join(' ')
}
