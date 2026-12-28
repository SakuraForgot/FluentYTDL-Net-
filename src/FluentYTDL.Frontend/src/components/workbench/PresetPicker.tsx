// Switches between named presets on the download page. Hidden while there is only one.
import { useI18n } from '@/i18n'
import { changePreset, presetName } from '@/stores/presetActions'
import { useAppStore } from '@/stores/useAppStore'
import { AppSelect } from '@/components/facade'

export function PresetPicker() {
  const { t } = useI18n()
  const presets = useAppStore((s) => s.settings?.presets)
  const active = useAppStore((s) => s.settings?.activePresetId)
  if (!presets || presets.length < 2 || !active) return null

  return (
    <AppSelect
      hideLabel
      label={t('settings.presets.title')}
      options={presets.map((p) => ({ value: p.id, label: presetName(p) }))}
      value={active}
      onChange={(id) => void changePreset({ action: 'use', id, name: null })}
      className="w-[150px]! min-w-[150px]!"
    />
  )
}
