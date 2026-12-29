// All components in one list, with what can be updated on top.
import { useEffect } from 'react'
import { RefreshCw } from 'lucide-react'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { formatWhen } from '@/presentation/format'
import { isUpdating, toolKey } from '@/presentation/toolUpdates'
import { checkToolUpdates, startToolUpdates } from '@/stores/toolUpdates'
import { useAppStore } from '@/stores/useAppStore'
import { AppButton, AppSettingGroup, showToast } from '@/components/facade'
import { ToolUpdateRow } from './ToolUpdateRow'

const report = (err: unknown) => showToast(presentRpcError(err), 'critical')

export function ToolUpdateList() {
  const { t } = useI18n()
  const updates = useAppStore((s) => s.toolUpdates)
  const checking = updates?.checking ?? true
  const count = updates?.updateCount ?? 0

  useEffect(() => {
    checkToolUpdates(false).catch(report)
  }, [])

  function summary() {
    if (checking || !updates) return t('settings.updates.checking')
    if (count > 0) return t('settings.updates.available', { count })
    const running = updates.items.filter(isUpdating).length
    if (running > 0) return t('settings.updates.updating', { count: running })
    if (!updates.checkedAtUtc) return ''
    const someFailed = updates.items.some((i) => i.phase === 'idle' && i.errorCode)
    return t(someFailed ? 'settings.updates.someNotChecked' : 'settings.updates.nothingNew', { when: formatWhen(updates.checkedAtUtc) })
  }

  return (
    <AppSettingGroup
      title={t('settings.updates.group')}
      actions={
        <div className="flex flex-wrap items-center gap-2">
          <span className="mr-1 text-[12px] text-[var(--text-2)]" aria-live="polite">{summary()}</span>
          <AppButton size="sm" icon={<RefreshCw className="size-3.5" />} disabled={checking} onClick={() => void checkToolUpdates(true).catch(report)}>
            {t('settings.updates.check')}
          </AppButton>
          {count > 0 && (
            <AppButton size="sm" variant="accent" onClick={() => void startToolUpdates().catch(report)}>
              {t('settings.updates.updateAll')}
            </AppButton>
          )}
        </div>
      }
    >
      {updates?.items.map((state) => <ToolUpdateRow key={toolKey(state.target)} state={state} />)}
    </AppSettingGroup>
  )
}
