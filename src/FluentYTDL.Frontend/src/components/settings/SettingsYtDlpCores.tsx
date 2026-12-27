import { useEffect, useState } from 'react'
import { Cookie, Package, RefreshCw, Repeat, Route, UserRound, UserRoundX } from 'lucide-react'
import {
  TOOLCHAIN_PROGRESS_PUSH_TOPIC,
  type ApplyOnlineYtDlpUpdateRequest,
  type AppSettings,
  type CheckToolUpdateRequest,
  type ImportLocalToolRequest,
  type PickFileSystemRequest,
  type PickFileSystemResponse,
  type ToolDownloadProgressPayload,
  type ToolReleaseCheckResult,
  type RouteIdentityKind,
  type YtDlpChannelKind,
} from '@/contracts/generated'
import { YTDLP_CORES } from '@/domain/sabrAdapter'
import { useI18n } from '@/i18n'
import { presentRpcError, presentYtDlpDescription } from '@/presentation/diagnostics'
import { enumLabel } from '@/presentation/enums'
import { HostRpcError, cancelRequest, invokeCommand, invokeCommandWithHandle, onHostPush } from '@/services/hostBridge'
import { chooseAccount } from '@/stores/accountActions'
import { useAppStore } from '@/stores/useAppStore'
import { AppButton, AppProgressBar, AppSelect, AppSettingCard, AppSettingGroup, AppSwitch, showToast, type SelectOption } from '@/components/facade'
import { useSettingsContext } from './settingsContext'

const AUTO = 'auto'
const ROUTE_IDENTITIES: readonly RouteIdentityKind[] = ['guest', 'account']
type CoreOption = YtDlpChannelKind | typeof AUTO

/** Which yt-dlp core is used without and with an account, and the four cores themselves. */
export function SettingsYtDlpCores() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const tools = useAppStore((s) => s.tools)
  const youtubeAuth = useAppStore((s) => s.youtubeAuth)
  const refreshTools = useAppStore((s) => s.refreshTools)
  const { savedCard, cardErrors, commitCard, flashSaved, setCardError, clearCardError } = useSettingsContext()

  const [releases, setReleases] = useState<Partial<Record<YtDlpChannelKind, ToolReleaseCheckResult>>>({})
  const [progress, setProgress] = useState<Partial<Record<YtDlpChannelKind, ToolDownloadProgressPayload>>>({})
  const [requestIds, setRequestIds] = useState<Partial<Record<YtDlpChannelKind, string>>>({})
  const [checking, setChecking] = useState(false)

  useEffect(
    () =>
      onHostPush<ToolDownloadProgressPayload>(TOOLCHAIN_PROGRESS_PUSH_TOPIC, (p) => {
        if (p.kind === 'yt_dlp' && p.ytDlpCore) setProgress((prev) => ({ ...prev, [p.ytDlpCore as YtDlpChannelKind]: p }))
      }),
    [],
  )
  // The list is sent again whenever an installation ended, also one that a download started by itself.
  useEffect(() => setProgress({}), [tools])

  if (!settings) return null

  const coreOptions: SelectOption<CoreOption>[] = [
    { value: AUTO, label: t('settings.cores.auto') },
    ...YTDLP_CORES.map((c) => ({ value: c, label: enumLabel('YtDlpChannelKind', c) })),
  ]
  const accounts = youtubeAuth?.profiles ?? []
  const activeAccount = accounts.find((p) => p.isActive) ?? accounts[0]
  const toolOf = (core: YtDlpChannelKind) => tools.find((x) => x.kind === 'yt_dlp' && x.ytDlpCore === core)
  const cardKey = (core: YtDlpChannelKind) => `yt_dlp:${core}`

  async function checkInstalled() {
    setChecking(true)
    for (const core of YTDLP_CORES.filter((c) => toolOf(c)?.exists)) {
      clearCardError(cardKey(core))
      try {
        const res = await invokeCommand<CheckToolUpdateRequest, ToolReleaseCheckResult>('toolchain.check_ytdlp', {
          channel: core,
          forceRefresh: true,
          toolKind: 'yt_dlp',
        })
        setReleases((prev) => ({ ...prev, [core]: res }))
      } catch (err) {
        setCardError(cardKey(core), presentRpcError(err))
      }
    }
    setChecking(false)
  }

  async function install(core: YtDlpChannelKind) {
    clearCardError(cardKey(core))
    setProgress((prev) => ({
      ...prev,
      [core]: { kind: 'yt_dlp', phase: 'downloading', downloadedBytes: 0, totalBytes: null, progressRatio: null, speedBytesPerSec: null, ytDlpCore: core },
    }))
    try {
      const rel = releases[core]
      const handle = invokeCommandWithHandle<ApplyOnlineYtDlpUpdateRequest, unknown>(
        'toolchain.update_ytdlp_online',
        { channel: core, downloadUrl: rel?.downloadUrl ?? null, toolKind: 'yt_dlp', expectedSha256: rel?.expectedSha256 ?? null },
        { timeoutMs: 300_000 },
      )
      setRequestIds((prev) => ({ ...prev, [core]: handle.requestId }))
      await handle.promise
      setReleases((prev) => ({ ...prev, [core]: undefined }))
      await refreshTools()
      flashSaved(cardKey(core))
    } catch (err) {
      if (err instanceof HostRpcError && err.code === 'request_cancelled') showToast(t('settings.components.updateCancelledToast'), 'info')
      else setCardError(cardKey(core), presentRpcError(err))
      setProgress((prev) => ({ ...prev, [core]: undefined }))
    }
  }

  async function importFile(core: YtDlpChannelKind) {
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
        toolKind: 'yt_dlp',
        filePath: picked.selectedPath,
        channel: core,
      })
      await refreshTools()
      flashSaved(cardKey(core))
      showToast(t('settings.components.importedToast', { version: res.version ?? '' }), 'success')
    } catch (err) {
      setCardError(cardKey(core), presentRpcError(err))
    }
  }

  const chooseCore = (key: 'guestCore' | 'accountCore', value: CoreOption) =>
    void commitCard(key, (d: AppSettings) => ({ ...d, [key]: value === AUTO ? null : value }))

  return (
    <>
      <AppSettingGroup title={t('settings.cores.routesGroup')}>
        <AppSettingCard
          icon={<Route className="size-4" />}
          title={t('settings.cores.firstTitle')}
          description={t('settings.cores.firstDesc')}
          saved={savedCard === 'firstRoute'}
          error={cardErrors.firstRoute}
        >
          <AppSelect
            hideLabel
            label={t('settings.cores.firstTitle')}
            options={ROUTE_IDENTITIES.map((r) => ({ value: r, label: enumLabel('RouteIdentityKind', r) }))}
            value={settings.firstRoute}
            onChange={(v) => void commitCard('firstRoute', (d) => ({ ...d, firstRoute: v }))}
          />
        </AppSettingCard>
        <AppSettingCard
          icon={<Repeat className="size-4" />}
          title={t('settings.cores.switchTitle')}
          description={t(settings.switchRouteOnFailure ? 'settings.cores.switchOnDesc' : `settings.cores.switchOffDesc.${settings.firstRoute}`)}
          saved={savedCard === 'switchRoute'}
          error={cardErrors.switchRoute}
        >
          <AppSwitch
            checked={settings.switchRouteOnFailure}
            size="sm"
            onChange={(v) => void commitCard('switchRoute', (d) => ({ ...d, switchRouteOnFailure: v }))}
          />
        </AppSettingCard>
        <AppSettingCard
          icon={<UserRoundX className="size-4" />}
          title={t('settings.cores.guestTitle')}
          description={t('settings.cores.guestDesc')}
          saved={savedCard === 'guestCore'}
          error={cardErrors.guestCore}
        >
          <AppSelect
            hideLabel
            label={t('settings.cores.guestTitle')}
            options={coreOptions}
            value={settings.guestCore ?? AUTO}
            onChange={(v) => chooseCore('guestCore', v)}
          />
        </AppSettingCard>
        <AppSettingCard
          icon={<Cookie className="size-4" />}
          title={t('settings.cores.accountTitle')}
          description={t('settings.cores.accountDesc')}
          saved={savedCard === 'accountCore'}
          error={cardErrors.accountCore}
        >
          <AppSelect
            hideLabel
            label={t('settings.cores.accountTitle')}
            options={coreOptions}
            value={settings.accountCore ?? AUTO}
            onChange={(v) => chooseCore('accountCore', v)}
          />
        </AppSettingCard>
        {activeAccount && (
          <AppSettingCard
            icon={<UserRound className="size-4" />}
            title={t('settings.cores.whichAccountTitle')}
            description={t('settings.cores.whichAccountDesc')}
          >
            <AppSelect
              hideLabel
              label={t('settings.cores.whichAccountTitle')}
              options={accounts.map((p) => ({ value: p.profileId, label: p.label }))}
              value={activeAccount.profileId}
              onChange={(id) => {
                const account = accounts.find((p) => p.profileId === id)
                if (account) void chooseAccount(account)
              }}
            />
          </AppSettingCard>
        )}
      </AppSettingGroup>

      <AppSettingGroup
        title={t('settings.cores.coresGroup')}
        actions={
          <AppButton size="sm" icon={<RefreshCw className="size-3.5" />} disabled={checking} onClick={() => void checkInstalled()}>
            {checking ? t('settings.components.checkingBtn') : t('settings.components.checkBtn')}
          </AppButton>
        }
      >
        {YTDLP_CORES.map((core) => {
          const tool = toolOf(core)
          const rel = releases[core]
          const busy = progress[core]
          const requestId = requestIds[core]
          return (
            <AppSettingCard
              key={core}
              icon={<Package className="size-4" />}
              title={enumLabel('YtDlpChannelKind', core)}
              description={`${t(`settings.cores.about.${core}`)} · ${presentYtDlpDescription(tool, rel)}`}
              saved={savedCard === cardKey(core)}
              error={cardErrors[cardKey(core)]}
              below={
                busy && (
                  <div className="space-y-1.5">
                    <AppProgressBar value={Math.round((busy.progressRatio ?? 0) * 100)} indeterminate={busy.progressRatio === null} />
                    <div className="flex justify-between text-[12px] text-[var(--text-2)]">
                      <span>{t('settings.components.phaseDownloading')}</span>
                      {requestId && (
                        <AppButton size="sm" variant="subtle" onClick={() => cancelRequest(requestId)}>
                          {t('common.cancel')}
                        </AppButton>
                      )}
                    </div>
                  </div>
                )
              }
            >
              {(!tool?.exists || rel?.updateAvailable) && (
                <AppButton size="sm" variant={tool?.exists ? 'accent' : undefined} disabled={Boolean(busy)} onClick={() => void install(core)}>
                  {tool?.exists ? t('settings.components.updateBtn') : t('settings.cores.downloadNow')}
                </AppButton>
              )}
              <AppButton size="sm" variant="subtle" disabled={Boolean(busy)} onClick={() => void importFile(core)}>
                {t('settings.components.importBtn')}
              </AppButton>
            </AppSettingCard>
          )
        })}
      </AppSettingGroup>
    </>
  )
}
