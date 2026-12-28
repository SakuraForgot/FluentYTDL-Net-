// The setting card that picks, adds, renames and removes named presets.
import { useState } from 'react'
import { Layers, MoreHorizontal, Pencil, Plus, Trash2 } from 'lucide-react'
import type { DownloadPreset } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { enumLabel } from '@/presentation/enums'
import { changePreset, presetName } from '@/stores/presetActions'
import { useAppStore } from '@/stores/useAppStore'
import {
  AppButton,
  AppDialog,
  AppDropdownMenu,
  AppDropdownMenuContent,
  AppDropdownMenuItem,
  AppDropdownMenuSeparator,
  AppDropdownMenuTrigger,
  AppInput,
  AppSelect,
  AppSettingCard,
} from '@/components/facade'

type Open = 'add' | 'rename' | 'remove' | null

export function SettingsPresets() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const [open, setOpen] = useState<Open>(null)
  const presets = settings?.presets ?? []
  const active = presets.find((p) => p.id === settings?.activePresetId)
  if (!active) return null

  return (
    <AppSettingCard
      icon={<Layers className="size-4" />}
      title={t('settings.presets.title')}
      description={t('settings.presets.desc')}
    >
      <AppSelect
        hideLabel
        label={t('settings.presets.title')}
        options={presets.map((p) => ({ value: p.id, label: presetName(p) }))}
        value={active.id}
        onChange={(id) => void changePreset({ action: 'use', id, name: null })}
      />
      <AppDropdownMenu>
        <AppDropdownMenuTrigger aria-label={t('settings.presets.more')} className="size-8! justify-center! px-0!">
          <MoreHorizontal className="size-4" />
        </AppDropdownMenuTrigger>
        <AppDropdownMenuContent align="end">
          <AppDropdownMenuItem onClick={() => setOpen('add')}>
            <Plus className="mr-2.5 size-4" />
            {enumLabel('DownloadPresetAction', 'add')}
          </AppDropdownMenuItem>
          <AppDropdownMenuItem onClick={() => setOpen('rename')}>
            <Pencil className="mr-2.5 size-4" />
            {enumLabel('DownloadPresetAction', 'rename')}
          </AppDropdownMenuItem>
          <AppDropdownMenuSeparator />
          <AppDropdownMenuItem destructive disabled={presets.length < 2} onClick={() => setOpen('remove')}>
            <Trash2 className="mr-2.5 size-4" />
            {enumLabel('DownloadPresetAction', 'remove')}
          </AppDropdownMenuItem>
        </AppDropdownMenuContent>
      </AppDropdownMenu>

      {(open === 'add' || open === 'rename') && <NameDialog preset={active} adding={open === 'add'} onClose={() => setOpen(null)} />}
      <AppDialog
        alert
        open={open === 'remove'}
        onOpenChange={(next) => !next && setOpen(null)}
        title={t('settings.presets.removeTitle', { name: presetName(active) })}
        description={t('settings.presets.removeDesc')}
        footer={
          <div className="flex justify-end gap-2">
            <AppButton size="sm" variant="subtle" onClick={() => setOpen(null)}>
              {t('common.cancel')}
            </AppButton>
            <AppButton
              size="sm"
              variant="danger"
              onClick={() => {
                setOpen(null)
                void changePreset({ action: 'remove', id: active.id, name: null })
              }}
            >
              {enumLabel('DownloadPresetAction', 'remove')}
            </AppButton>
          </div>
        }
      />
    </AppSettingCard>
  )
}

function NameDialog({ preset, adding, onClose }: { preset: DownloadPreset; adding: boolean; onClose: () => void }) {
  const { t } = useI18n()
  const [name, setName] = useState(adding ? '' : presetName(preset))

  async function save() {
    if (!name.trim()) return
    const done = await changePreset(adding ? { action: 'add', id: null, name } : { action: 'rename', id: preset.id, name })
    if (done) onClose()
  }

  return (
    <AppDialog
      open
      onOpenChange={(open) => !open && onClose()}
      title={adding ? enumLabel('DownloadPresetAction', 'add') : enumLabel('DownloadPresetAction', 'rename')}
      description={adding ? t('settings.presets.addDesc', { name: presetName(preset) }) : undefined}
      footer={
        <div className="flex justify-end gap-2">
          <AppButton size="sm" variant="subtle" onClick={onClose}>
            {t('common.cancel')}
          </AppButton>
          <AppButton size="sm" variant="accent" disabled={!name.trim()} onClick={() => void save()}>
            {t('common.save')}
          </AppButton>
        </div>
      }
    >
      <div className="py-2">
        <AppInput
          size="sm"
          label={t('settings.presets.nameLabel')}
          placeholder={t('settings.presets.namePlaceholder')}
          value={name}
          onChange={setName}
          onEnter={() => void save()}
          className="w-full"
        />
      </div>
    </AppDialog>
  )
}
