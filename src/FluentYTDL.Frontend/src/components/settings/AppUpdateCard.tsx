// The program itself: its version, a newer one, and the way from one to the other.
import { useEffect, useState } from 'react'
import { AppWindow, ExternalLink, FileText, MoreHorizontal, RefreshCw, Undo2, X } from 'lucide-react'
import type { AppRelease } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { appUpdateProblem, appUpdateStep, appUpdateSummary, isPreparing, noteLines } from '@/presentation/appUpdate'
import { presentRpcError } from '@/presentation/diagnostics'
import { cancelAppUpdate, checkAppUpdate, prepareAppUpdate, restartToUpdate, useAppUpdateStore } from '@/stores/appUpdate'
import { useAppStore } from '@/stores/useAppStore'
import {
  AppButton,
  AppDialog,
  AppDropdownMenu,
  AppDropdownMenuContent,
  AppDropdownMenuItem,
  AppDropdownMenuTrigger,
  AppProgressBar,
  AppSettingCard,
} from '@/components/facade'
import { useSettingsContext } from './settingsContext'

export function AppUpdateCard() {
  const { t } = useI18n()
  const update = useAppUpdateStore((s) => s.update)
  const appVersion = useAppStore((s) => s.appVersion)
  const { cardErrors, commitCard } = useSettingsContext()
  const [error, setError] = useState<string | null>(null)
  const [notesOpen, setNotesOpen] = useState(false)

  const attempt = (work: () => Promise<unknown>) => {
    setError(null)
    work().catch((err: unknown) => setError(presentRpcError(err)))
  }

  useEffect(() => {
    checkAppUpdate(false).catch((err: unknown) => setError(presentRpcError(err)))
  }, [])

  const release = update?.release ?? null
  const preparing = update !== null && isPreparing(update)
  const resting = update !== null && !update.checking && (update.phase === 'idle' || update.phase === 'failed')
  const openPage = () => window.open(release!.pageUrl, '_blank')
  const skip = (version: string | null) => void commitCard('appUpdate', (d) => ({ ...d, skippedAppVersion: version }))

  function mainButton() {
    if (preparing) return <AppButton size="sm" onClick={() => attempt(cancelAppUpdate)}>{t('common.cancel')}</AppButton>
    if (update?.phase === 'ready') {
      return <AppButton size="sm" variant="accent" onClick={() => attempt(restartToUpdate)}>{t('settings.appUpdate.restart')}</AppButton>
    }
    if (update?.phase === 'restarting') return null
    if (release && !update?.skipped && resting) {
      return release.package ? (
        <AppButton size="sm" variant="accent" onClick={() => attempt(prepareAppUpdate)}>
          {t(update?.phase === 'failed' ? 'common.retry' : 'settings.updates.update')}
        </AppButton>
      ) : (
        <AppButton size="sm" variant="accent" onClick={openPage}>{t('settings.appUpdate.openPage')}</AppButton>
      )
    }
    return checkButton()
  }

  const checkButton = () => (
    <AppButton size="sm" icon={<RefreshCw className="size-3.5" />} disabled={!resting} onClick={() => attempt(() => checkAppUpdate(true))}>
      {t('settings.updates.check')}
    </AppButton>
  )

  function below() {
    if (update && preparing) {
      const percent = update.phase === 'downloading' && update.totalBytes ? (update.downloadedBytes / update.totalBytes) * 100 : 100
      return (
        <div className="flex flex-col gap-1.5">
          <AppProgressBar value={percent} indeterminate={update.phase === 'verifying'} />
          <span className="text-[12px] text-[var(--text-2)] tabular-nums">{appUpdateStep(update)}</span>
        </div>
      )
    }
    const problem = error ?? (update && appUpdateProblem(update))
    return problem && <p className="text-[12px] text-[var(--critical)]">{problem}</p>
  }

  return (
    <AppSettingCard
      icon={<AppWindow className="size-4" />}
      title={t('settings.components.appVersionTitle', { version: appVersion })}
      description={appUpdateSummary(update)}
      error={cardErrors.appUpdate}
      below={below()}
    >
      {mainButton()}
      {release && (
        <AppDropdownMenu>
          <AppDropdownMenuTrigger aria-label={t('settings.updates.more', { name: 'FluentYTDL' })} className="size-8! justify-center! px-0!">
            <MoreHorizontal className="size-4" />
          </AppDropdownMenuTrigger>
          <AppDropdownMenuContent align="end">
            {release.notes && (
              <AppDropdownMenuItem onClick={() => setNotesOpen(true)}>
                <FileText className="mr-2.5 size-4" />
                {t('settings.updates.notes')}
              </AppDropdownMenuItem>
            )}
            <AppDropdownMenuItem onClick={openPage}>
              <ExternalLink className="mr-2.5 size-4" />
              {t('settings.appUpdate.openPage')}
            </AppDropdownMenuItem>
            {resting && (
              <AppDropdownMenuItem onClick={() => skip(update.skipped ? null : release.version)}>
                {update.skipped ? <Undo2 className="mr-2.5 size-4" /> : <X className="mr-2.5 size-4" />}
                {t(update.skipped ? 'settings.appUpdate.unskip' : 'settings.appUpdate.skip')}
              </AppDropdownMenuItem>
            )}
          </AppDropdownMenuContent>
        </AppDropdownMenu>
      )}
      {release && <NotesDialog open={notesOpen} onClose={() => setNotesOpen(false)} release={release} />}
    </AppSettingCard>
  )
}

function NotesDialog({ open, onClose, release }: { open: boolean; onClose: () => void; release: AppRelease }) {
  const { t } = useI18n()
  return (
    <AppDialog
      open={open}
      onOpenChange={(next) => !next && onClose()}
      title={t('settings.appUpdate.notesTitle', { version: release.version })}
      footer={
        <div className="flex justify-end">
          <AppButton size="sm" onClick={onClose}>{t('common.close')}</AppButton>
        </div>
      }
    >
      <div className="flex max-h-[50vh] flex-col gap-1.5 overflow-y-auto py-2 text-[13px] leading-[20px] text-[var(--text-1)] select-text">
        {noteLines(release.notes ?? '').map((line, i) => (
          <p key={i} className={line.kind === 'heading' ? 'mt-2 font-semibold first:mt-0' : line.kind === 'item' ? 'pl-4 -indent-3' : ''}>
            {line.kind === 'item' ? `• ${line.text}` : line.text}
          </p>
        ))}
      </div>
    </AppDialog>
  )
}
