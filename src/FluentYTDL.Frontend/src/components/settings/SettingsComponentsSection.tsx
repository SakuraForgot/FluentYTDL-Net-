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
  type YtDlpChannelKind,
} from '@/contracts/generated'
import { AVAILABLE_YTDLP_CHANNELS, resolveEffectiveYtDlpChannel } from '@/domain/sabrAdapter'
import { useI18n } from '@/i18n'
import {
  presentCompanionToolDescription,
  presentRpcError,
  presentVerificationComponentSummary,
  presentYtDlpDescription,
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
  showToast,
  type SelectOption,
} from '@/components/facade'
import { useSettingsContext } from './settingsContext'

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

  const [ytRelease, setYtRelease] = useState<ToolReleaseCheckResult | null>(null)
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

  const ytTool = tools.find((x) => x.kind === 'yt_dlp')
  const potTool = tools.find((x) => x.kind === 'pot_provider')
  const effChannel = resolveEffectiveYtDlpChannel(settings.ytDlpChannel)
  const potSummary = presentVerificationComponentSummary(potTool, potStatus, potRelease, settings.potEnabled)

  const ytChannelOptions: SelectOption<YtDlpChannelKind>[] = AVAILABLE_YTDLP_CHANNELS.map((c) => ({
    value: c,
    label: enumLabel('YtDlpChannelKind', c),
  }))

  const appChannelOptions: SelectOption<AppUpdateChannelKind>[] = (['stable', 'pre'] as const).map((v) => ({
    value: v,
    label: enumLabel('AppUpdateChannelKind', v),
  }))

  async function checkTool(kind: ExternalToolKind) {
    setBusyTool(`check-${kind}`)
    clearCardError(kind)
    try {
      const cmd = kind === 'yt_dlp' ? 'toolchain.check_ytdlp' : 'toolchain.check_tool'
      const res = await invokeCommand<CheckToolUpdateRequest, ToolReleaseCheckResult>(cmd, {
        channel: effChannel,
        forceRefresh: true,
        toolKind: kind,
      })
      if (kind === 'yt_dlp') setYtRelease(res)
      else if (kind === 'pot_provider') setPotRelease(res)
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
      const cmd = kind === 'yt_dlp' ? 'toolchain.update_ytdlp_online' : 'toolchain.update_tool_online'
      const rel = kind === 'yt_dlp' ? ytRelease : kind === 'pot_provider' ? potRelease : companionReleases[kind]
      const handle = invokeCommandWithHandle<ApplyOnlineYtDlpUpdateRequest, unknown>(
        cmd,
        {
          channel: effChannel,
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
      })
      await refreshTools()
      flashSaved(kind)
      showToast(t('settings.components.importedToast', { version: res.version ?? '' }), 'success')
    } catch (err) {
      setCardError(kind, presentRpcError(err))
    }
  }

  return (
    <div className="flex flex-col gap-6">
      <div className="flex flex-col gap-2.5">
        <div className="flex items-center justify-between">
          <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.components.toolsGroup')}</h2>
          <AppButton
            size="sm"
            icon={<RefreshCw className="size-3.5" />}
            disabled={Boolean(busyTool)}
            onClick={async () => {
              for (const k of ['yt_dlp', 'pot_provider', ...COMPANION_TOOLS] as ExternalToolKind[]) {
                await checkTool(k)
              }
            }}
          >
            {t('settings.components.checkAllBtn')}
          </AppButton>
        </div>

        <AppSettingCard
          icon={<Package className="size-4" />}
          title="yt-dlp"
          description={presentYtDlpDescription(ytTool, ytRelease)}
          saved={savedCard === 'yt_dlp'}
          error={cardErrors.yt_dlp}
          below={
            progress.yt_dlp ? (
              <div className="space-y-1.5">
                <AppProgressBar
                  value={Math.round((progress.yt_dlp.progressRatio ?? 0) * 100)}
                  indeterminate={progress.yt_dlp.progressRatio === null}
                />
                <div className="flex justify-between text-xs text-[var(--text-2)]">
                  <span>{t('settings.components.phaseDownloading')}</span>
                  <AppButton size="sm" variant="subtle" onClick={() => activeReqId.yt_dlp && cancelRequest(activeReqId.yt_dlp)}>
                    {t('common.cancel')}
                  </AppButton>
                </div>
              </div>
            ) : undefined
          }
        >
          <AppButton size="sm" disabled={busyTool === 'check-yt_dlp'} onClick={() => void checkTool('yt_dlp')}>
            {busyTool === 'check-yt_dlp' ? t('settings.components.checkingBtn') : t('settings.components.checkBtn')}
          </AppButton>
          {ytRelease?.updateAvailable && (
            <AppButton size="sm" variant="accent" onClick={() => void updateToolOnline('yt_dlp')}>
              {t('settings.components.updateBtn')}
            </AppButton>
          )}
          <AppButton size="sm" variant="subtle" onClick={() => void importLocalTool('yt_dlp')}>
            {t('settings.components.importBtn')}
          </AppButton>
        </AppSettingCard>

        <AppSettingCard
          title={t('settings.components.channelTitle')}
          description={t(`settings.components.channelDesc.${effChannel}`)}
          saved={savedCard === 'ytChannel'}
          error={cardErrors.ytChannel}
        >
          <AppSelect
            hideLabel
            label={t('settings.components.channelTitle')}
            options={ytChannelOptions}
            value={effChannel}
            onChange={(c) => void commitCard('ytChannel', (d) => ({ ...d, ytDlpChannel: c }))}
          />
        </AppSettingCard>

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
      </div>

      <div className="flex flex-col gap-2.5">
        <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.components.appGroup')}</h2>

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
      </div>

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
