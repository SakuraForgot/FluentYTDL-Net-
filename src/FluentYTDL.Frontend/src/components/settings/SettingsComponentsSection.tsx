import { useEffect, useState } from 'react'
import { Package, RefreshCw, ShieldCheck } from 'lucide-react'
import {
  TOOLCHAIN_PROGRESS_PUSH_TOPIC,
  type ApplyOnlineYtDlpUpdateRequest,
  type AppUpdateChannelKind,
  type CheckToolUpdateRequest,
  type ExternalToolKind,
  type ImportLegacyDataRequest,
  type ImportLocalToolRequest,
  type LegacyImportResult,
  type PickFileSystemRequest,
  type PickFileSystemResponse,
  type ToolDownloadProgressPayload,
  type ToolReleaseCheckResult,
} from '@/contracts/generated'
import { useI18n } from '@/i18n'
import {
  presentCompanionToolDescription,
  presentRpcError,
  presentVerificationComponentSummary,
} from '@/presentation/diagnostics'
import { enumLabel } from '@/presentation/enums'
import { HostRpcError, cancelRequest, invokeCommand, invokeCommandWithHandle, onHostPush } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useTasksStore } from '@/stores/useTasksStore'
import {
  AppButton,
  AppDialog,
  AppInput,
  AppProgressBar,
  AppQualityBadge,
  AppSelect,
  AppSettingCard,
  AppSettingGroup,
  showToast,
  type SelectOption,
} from '@/components/facade'
import { useSettingsContext } from './settingsContext'
import { SettingsYtDlpCores } from './SettingsYtDlpCores'

const COMPANION_TOOLS: readonly ExternalToolKind[] = ['ffmpeg', 'deno', 'atomic_parsley']

export function SettingsComponentsSection() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const appVersion = useAppStore((s) => s.appVersion)
  const tools = useAppStore((s) => s.tools)
  const potStatus = useAppStore((s) => s.potStatus)
  const refreshTools = useAppStore((s) => s.refreshTools)
  const bootstrap = useAppStore((s) => s.bootstrap)
  const refreshTasks = useTasksStore((s) => s.refreshTasks)

  const { savedCard, cardErrors, commitCard, flashSaved, setCardError, clearCardError } = useSettingsContext()

  const [companionReleases, setCompanionReleases] = useState<Partial<Record<ExternalToolKind, ToolReleaseCheckResult>>>({})
  const [potRelease, setPotRelease] = useState<ToolReleaseCheckResult | null>(null)
  const [progress, setProgress] = useState<Partial<Record<ExternalToolKind, ToolDownloadProgressPayload>>>({})
  const [busyTool, setBusyTool] = useState<string | null>(null)
  const [activeReqId, setActiveReqId] = useState<Record<string, string>>({})
  const [legacyOpen, setLegacyOpen] = useState(false)
  const [legacyConfigPath, setLegacyConfigPath] = useState('')
  const [legacyDbPath, setLegacyDbPath] = useState('')

  useEffect(() => {
    const unlisten = onHostPush<ToolDownloadProgressPayload>(TOOLCHAIN_PROGRESS_PUSH_TOPIC, (p) => {
      setProgress((prev) => ({ ...prev, [p.kind]: p }))
    })
    return unlisten
  }, [])

  if (!settings) return null

  const potTool = tools.find((x) => x.kind === 'pot_provider')
  const potSummary = presentVerificationComponentSummary(potTool, potStatus, potRelease, settings.potEnabled)

  const appChannelOptions: SelectOption<AppUpdateChannelKind>[] = (['stable', 'pre'] as const).map((v) => ({
    value: v,
    label: enumLabel('AppUpdateChannelKind', v),
  }))

  async function checkTool(kind: ExternalToolKind) {
    setBusyTool(`check-${kind}`)
    clearCardError(kind)
    try {
      const res = await invokeCommand<CheckToolUpdateRequest, ToolReleaseCheckResult>('toolchain.check_tool', {
        channel: 'stable',
        forceRefresh: true,
        toolKind: kind,
      })
      if (kind === 'pot_provider') setPotRelease(res)
      else setCompanionReleases((p) => ({ ...p, [kind]: res }))
      if (!res.updateAvailable) flashSaved(kind)
    } catch (err) {
      setCardError(kind, presentRpcError(err))
    } finally {
      setBusyTool(null)
    }
  }

  async function updateToolOnline(kind: ExternalToolKind) {
    setBusyTool(`update-${kind}`)
    clearCardError(kind)
    try {
      const rel = kind === 'pot_provider' ? potRelease : companionReleases[kind]
      const handle = invokeCommandWithHandle<ApplyOnlineYtDlpUpdateRequest, unknown>(
        'toolchain.update_tool_online',
        {
          channel: 'stable',
          downloadUrl: rel?.downloadUrl ?? null,
          toolKind: kind,
          expectedSha256: rel?.expectedSha256 ?? null,
        },
        { timeoutMs: 300_000 },
      )
      setActiveReqId((p) => ({ ...p, [kind]: handle.requestId }))
      await handle.promise
      await refreshTools()
      flashSaved(kind)
    } catch (err) {
      if (err instanceof HostRpcError && err.code === 'request_cancelled') {
        showToast(t('settings.components.updateCancelledToast'), 'info')
      } else {
        setCardError(kind, presentRpcError(err))
      }
    } finally {
      setBusyTool(null)
      setProgress((p) => {
        const next = { ...p }
        delete next[kind]
        return next
      })
    }
  }

  async function importLocalTool(kind: ExternalToolKind) {
    try {
      const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
        mode: 'open_file',
        title: t('settings.components.importTitle'),
        initialDirectory: null,
        filter: null,
        defaultFileName: null,
      })
      if (picked.cancelled || !picked.selectedPath) return
      const res = await invokeCommand<ImportLocalToolRequest, { version?: string | null }>('toolchain.import_local', {
        toolKind: kind,
        filePath: picked.selectedPath,
        channel: 'stable',
      })
      await refreshTools()
      flashSaved(kind)
      showToast(t('settings.components.importedToast', { version: res.version ?? '' }), 'success')
    } catch (err) {
      setCardError(kind, presentRpcError(err))
    }
  }

  return (
    <div className="flex flex-col gap-8">
      <SettingsYtDlpCores />
      <AppSettingGroup
        title={t('settings.components.toolsGroup')}
        actions={
          <AppButton
            size="sm"
            icon={<RefreshCw className="size-3.5" />}
            disabled={Boolean(busyTool)}
            onClick={async () => {
              for (const k of ['pot_provider', ...COMPANION_TOOLS] as ExternalToolKind[]) {
                await checkTool(k)
              }
            }}
          >
            {t('settings.components.checkAllBtn')}
          </AppButton>
        }
      >

        <AppSettingCard
          icon={<ShieldCheck className="size-4" />}
          title={t('settings.components.potTitle')}
          description={potSummary.description}
          saved={savedCard === 'pot_provider'}
          error={cardErrors.pot_provider}
        >
          <AppQualityBadge
            badge={{
              key: 'pot',
              text: potSummary.tone === 'ok' ? t('settings.components.potHealthy') : t('settings.components.potFixBtn'),
              tone: potSummary.tone === 'ok' ? 'green' : potSummary.tone === 'bad' ? 'red' : 'orange',
            }}
            compact
          />
          {potSummary.needsRepair && (
            <AppButton
              size="sm"
              variant="accent"
              onClick={async () => {
                await invokeCommand('pot.repair')
                await refreshTools()
                flashSaved('pot_provider')
                showToast(t('settings.components.potRepairedToast'), 'success')
              }}
            >
              {t('settings.components.potFixBtn')}
            </AppButton>
          )}
          <AppButton size="sm" onClick={() => void checkTool('pot_provider')}>
            {t('settings.components.checkBtn')}
          </AppButton>
        </AppSettingCard>

        {COMPANION_TOOLS.map((kind) => {
          const tool = tools.find((x) => x.kind === kind)
          const rel = companionReleases[kind]
          return (
            <AppSettingCard
              key={kind}
              icon={<Package className="size-4" />}
              title={enumLabel('ExternalToolKind', kind)}
              description={presentCompanionToolDescription(tool, rel)}
              saved={savedCard === kind}
              error={cardErrors[kind]}
            >
              <AppButton size="sm" onClick={() => void checkTool(kind)}>{t('settings.components.checkBtn')}</AppButton>
              {rel?.updateAvailable && (
                <AppButton size="sm" variant="accent" onClick={() => void updateToolOnline(kind)}>
                  {t('settings.components.updateBtn')}
                </AppButton>
              )}
              <AppButton size="sm" variant="subtle" onClick={() => void importLocalTool(kind)}>
                {t('settings.components.importBtn')}
              </AppButton>
            </AppSettingCard>
          )
        })}
      </AppSettingGroup>

      <AppSettingGroup title={t('settings.components.appGroup')}>

        <AppSettingCard
          title={t('settings.components.appVersionTitle', { version: appVersion })}
          description={t('settings.components.appVersionDesc')}
        />

        <AppSettingCard
          title={t('settings.components.appChannelTitle')}
          description={t('settings.components.appChannelDesc')}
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
                const res = await invokeCommand<ImportLegacyDataRequest, LegacyImportResult>('legacy.import', {
                  configJsonPath: legacyConfigPath.trim() || null,
                  legacyDbPath: legacyDbPath.trim() || null,
                })
                await bootstrap()
                await refreshTasks()
                setLegacyOpen(false)
                showToast(t('settings.components.legacyResultToast', { tasks: res.importedTaskCount }), 'success')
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
