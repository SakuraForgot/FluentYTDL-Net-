// One component: its version, the one thing to do about it, and how far a running update is.
import { useState } from 'react'
import { ExternalLink, FolderInput, Info, MoreHorizontal, Package, ShieldCheck, Wrench } from 'lucide-react'
import type { ImportLocalToolRequest, PickFileSystemRequest, PickFileSystemResponse, ToolStatusRecord, ToolUpdateState } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { formatDate } from '@/presentation/format'
import {
  isUpdating,
  toolName,
  toolSummary,
  updateFailure,
  updatePercent,
  updateStep,
  verificationProblem,
  waitsForTasks,
} from '@/presentation/toolUpdates'
import { invokeCommand } from '@/services/hostBridge'
import { cancelToolUpdate, startToolUpdates } from '@/stores/toolUpdates'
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
  showToast,
} from '@/components/facade'

export function ToolUpdateRow({ state }: { state: ToolUpdateState }) {
  const { t } = useI18n()
  const { target, phase, release } = state
  const tool = useAppStore((s) => s.tools.find((x) => x.kind === target.kind && x.ytDlpCore === target.ytDlpCore))
  const potStatus = useAppStore((s) => s.potStatus)
  const potEnabled = useAppStore((s) => s.settings?.potEnabled ?? false)
  const [error, setError] = useState<string | null>(null)
  const [details, setDetails] = useState(false)
  const [repairing, setRepairing] = useState(false)

  const isPot = target.kind === 'pot_provider'
  const running = isUpdating(state)
  const waiting = waitsForTasks(state, tool)
  const problem = isPot && !running && !repairing ? verificationProblem(tool, potStatus, potEnabled) : null
  const percent = running ? updatePercent(state) : null

  async function attempt(work: () => Promise<unknown>) {
    setError(null)
    try {
      await work()
    } catch (err) {
      setError(presentRpcError(err))
    }
  }

  const start = () => void attempt(() => startToolUpdates([target]))

  const repair = () =>
    void attempt(async () => {
      setRepairing(true)
      try {
        await invokeCommand('pot.repair', undefined, { timeoutMs: 0 })
        showToast(t('settings.updates.repairedToast'), 'success')
      } finally {
        setRepairing(false)
      }
    })

  const importFile = () =>
    void attempt(async () => {
      const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>(
        'dialog.pick_fs',
        { mode: 'open_file', title: t('settings.updates.import'), initialDirectory: null, filter: null, defaultFileName: null },
        { timeoutMs: 0 },
      )
      if (picked.cancelled || !picked.selectedPath) return
      const res = await invokeCommand<ImportLocalToolRequest, ToolStatusRecord>(
        'toolchain.import_local',
        { toolKind: target.kind, filePath: picked.selectedPath, channel: target.ytDlpCore ?? 'stable' },
        { timeoutMs: 0 },
      )
      showToast(t('settings.updates.importedToast', { version: res.version ?? '' }), 'success')
    })

  function mainButton() {
    if (running) {
      return state.canCancel && (
        <AppButton size="sm" onClick={() => void attempt(() => cancelToolUpdate(target))}>{t('common.cancel')}</AppButton>
      )
    }
    if (waiting || repairing) return null
    if (phase === 'failed') return <AppButton size="sm" variant="accent" onClick={start}>{t('common.retry')}</AppButton>
    if (!tool?.exists) return <AppButton size="sm" onClick={start}>{t('settings.updates.download')}</AppButton>
    if (problem?.canRepair) return <AppButton size="sm" variant="accent" onClick={repair}>{t('settings.updates.repair')}</AppButton>
    if (release?.verdict === 'update' || release?.verdict === 'optional_update') {
      return (
        <AppButton size="sm" variant={release.verdict === 'update' ? 'accent' : undefined} onClick={start}>
          {t('settings.updates.update')}
        </AppButton>
      )
    }
    return null
  }

  function below() {
    if (running || repairing) {
      return (
        <div className="flex flex-col gap-1.5">
          <AppProgressBar value={percent ?? 0} indeterminate={percent === null} />
          <span className="text-[12px] text-[var(--text-2)] tabular-nums">{running ? updateStep(state) : t('settings.updates.repairing')}</span>
        </div>
      )
    }
    if (waiting) return <p className="text-[12px] text-[var(--text-2)]">{t('settings.updates.waiting')}</p>
    const trouble = error ?? (phase === 'failed' ? updateFailure(state, tool) : problem?.text)
    return trouble && <p className="text-[12px] text-[var(--critical)]">{trouble}</p>
  }

  return (
    <AppSettingCard
      icon={isPot ? <ShieldCheck className="size-4" /> : <Package className="size-4" />}
      title={toolName(target)}
      description={toolSummary(state, tool)}
      below={below()}
    >
      {mainButton()}
      <AppDropdownMenu>
        <AppDropdownMenuTrigger aria-label={t('settings.updates.more', { name: toolName(target) })} className="size-8! justify-center! px-0!">
          <MoreHorizontal className="size-4" />
        </AppDropdownMenuTrigger>
        <AppDropdownMenuContent align="end">
          <AppDropdownMenuItem onClick={() => setDetails(true)}>
            <Info className="mr-2.5 size-4" />
            {t('settings.updates.details')}
          </AppDropdownMenuItem>
          {release?.releaseNotesUrl && (
            <AppDropdownMenuItem onClick={() => window.open(release.releaseNotesUrl!, '_blank')}>
              <ExternalLink className="mr-2.5 size-4" />
              {t('settings.updates.notes')}
            </AppDropdownMenuItem>
          )}
          <AppDropdownMenuItem disabled={running || waiting || repairing} onClick={importFile}>
            <FolderInput className="mr-2.5 size-4" />
            {t('settings.updates.import')}
          </AppDropdownMenuItem>
          {isPot && tool?.exists && (
            <AppDropdownMenuItem disabled={running || waiting || repairing} onClick={repair}>
              <Wrench className="mr-2.5 size-4" />
              {t('settings.updates.repair')}
            </AppDropdownMenuItem>
          )}
        </AppDropdownMenuContent>
      </AppDropdownMenu>
      <ToolDetailsDialog open={details} onClose={() => setDetails(false)} state={state} tool={tool} />
    </AppSettingCard>
  )
}

function ToolDetailsDialog({ open, onClose, state, tool }: { open: boolean; onClose: () => void; state: ToolUpdateState; tool: ToolStatusRecord | undefined }) {
  const { t } = useI18n()
  const { target, release } = state
  const facts: [string, string | null | undefined][] = [
    [t('settings.updates.factInstalled'), tool?.exists ? (tool.version ?? t('common.unknown')) : t('settings.updates.missing')],
    [t('settings.updates.factInstalledFrom'), tool?.channel === 'local' ? t('settings.updates.fromFile') : tool?.releaseTag],
    [t('settings.updates.factLatest'), release?.latestVersion],
    [t('settings.updates.factRelease'), release?.latestReleaseTag],
    [t('settings.updates.factPublished'), release?.latestPublishedAtUtc && formatDate(release.latestPublishedAtUtc)],
    [t('settings.updates.factPath'), tool?.executablePath],
  ]
  return (
    <AppDialog
      open={open}
      onOpenChange={(next) => !next && onClose()}
      title={toolName(target)}
      description={target.ytDlpCore ? t(`settings.cores.about.${target.ytDlpCore}`) : t(`settings.updates.about.${target.kind}`)}
      footer={
        <div className="flex justify-end">
          <AppButton size="sm" onClick={onClose}>{t('common.close')}</AppButton>
        </div>
      }
    >
      <dl className="grid grid-cols-[auto_1fr] gap-x-5 gap-y-2 py-2 text-[13px]">
        {facts.filter(([, value]) => value).map(([label, value]) => (
          <div key={label} className="contents">
            <dt className="text-[var(--text-2)]">{label}</dt>
            <dd className="break-all text-[var(--text-1)] select-text">{value}</dd>
          </div>
        ))}
      </dl>
    </AppDialog>
  )
}
