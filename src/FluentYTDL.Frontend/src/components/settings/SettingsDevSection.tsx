import { useEffect, useState } from 'react'
import { CheckCircle2, Code2, ShieldCheck, Terminal, XCircle } from 'lucide-react'
import type {
  AuthOperationResponse,
  CustomArgsValidationResult,
  PotDiagnosticStatus,
  ToggleSabrFlagRequest,
  ValidateCustomArgsRequest,
} from '@/contracts/generated'
import { SHOW_DEV_SABR_SIMULATION } from '@/domain/sabrAdapter'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { invokeCommand, isMockHost } from '@/services/hostBridge'
import { triggerMockRateLimit } from '@/services/mock/mockHost'
import { useAppStore } from '@/stores/useAppStore'
import { AppButton, AppInput, AppSettingCard, AppSwitch } from '@/components/facade'
import { useSettingsContext } from './settingsContext'

export function SettingsDevSection() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const appRoot = useAppStore((s) => s.appRoot)
  const dataRoot = useAppStore((s) => s.dataRoot)
  const potStatus = useAppStore((s) => s.potStatus)
  const youtubeAuth = useAppStore((s) => s.youtubeAuth)
  const customArgsValidation = useAppStore((s) => s.customArgsValidation)
  const updateAuthStatus = useAppStore((s) => s.updateAuthStatus)
  const navigateTo = useAppStore((s) => s.navigateTo)
  const setWelcomeWizardOpen = useAppStore((s) => s.setWelcomeWizardOpen)

  const { savedCard, cardErrors, commitCard, flashSaved, setCardError, clearCardError } = useSettingsContext()

  const [discoveryDraft, setDiscoveryDraft] = useState('')
  const [downloadDraft, setDownloadDraft] = useState('')
  const [argsVal, setArgsVal] = useState<CustomArgsValidationResult | null>(customArgsValidation)
  const [potBusy, setPotBusy] = useState(false)

  useEffect(() => {
    if (!settings) return
    setDiscoveryDraft(settings.customDiscoveryArgs)
    setDownloadDraft(settings.customDownloadArgs)
    setArgsVal(customArgsValidation)
  }, [settings, customArgsValidation])

  if (!settings) return null

  const activeYtProf = youtubeAuth?.profiles.find((p) => p.isActive) ?? youtubeAuth?.profiles[0] ?? null

  async function runPot(cmd: 'pot.probe' | 'pot.invalidate_cache' | 'pot.restart') {
    setPotBusy(true)
    clearCardError('devPot')
    try {
      const next = await invokeCommand<undefined, PotDiagnosticStatus>(cmd)
      useAppStore.setState({ potStatus: next })
      flashSaved('devPot')
    } catch (err) {
      setCardError('devPot', presentRpcError(err))
    } finally {
      setPotBusy(false)
    }
  }

  return (
    <div className="flex flex-col gap-6">
      <div className="flex flex-col gap-2.5">
        <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.dev.groupTitle')}</h2>
        <AppSettingCard
          icon={<Code2 className="size-4" />}
          title={t('settings.dev.toggleTitle')}
          description={t('settings.dev.toggleDesc')}
          saved={savedCard === 'devMode'}
          error={cardErrors.devMode}
        >
          <AppSwitch
            checked={settings.developerMode}
            size="sm"
            onChange={(v) => void commitCard('devMode', (d) => ({ ...d, developerMode: v }))}
          />
        </AppSettingCard>
      </div>

      {settings.developerMode && (
        <>
          <div className="flex flex-col gap-2.5">
            <AppSettingCard
              icon={<ShieldCheck className="size-4" />}
              title={t('settings.dev.potCardTitle')}
              description={
                potStatus?.serverRunning
                  ? t('settings.dev.potRunning', { port: potStatus.port })
                  : t('settings.dev.potStopped')
              }
              saved={savedCard === 'devPot'}
              error={cardErrors.devPot}
              below={
                potStatus?.probeSteps.length ? (
                  <div className="space-y-1 font-mono text-xs">
                    {potStatus.probeSteps.map((step) => (
                      <div key={step.stepKey} className="flex items-center gap-2">
                        {step.passed ? (
                          <CheckCircle2 className="size-3.5 text-[var(--success)]" />
                        ) : (
                          <XCircle className="size-3.5 text-[var(--critical)]" />
                        )}
                        <span className="font-semibold">{step.stepKey}</span>
                        <span className="truncate text-[var(--text-2)]">{step.detail}</span>
                      </div>
                    ))}
                  </div>
                ) : undefined
              }
            >
              <AppButton size="sm" disabled={potBusy} onClick={() => void runPot('pot.probe')}>
                {t('settings.dev.potProbeBtn')}
              </AppButton>
              <AppButton size="sm" disabled={potBusy} onClick={() => void runPot('pot.invalidate_cache')}>
                {t('settings.dev.potInvalidateBtn')}
              </AppButton>
              <AppButton size="sm" disabled={potBusy} onClick={() => void runPot('pot.restart')}>
                {t('settings.dev.potRestartBtn')}
              </AppButton>
            </AppSettingCard>

            <AppSettingCard
              title={t('settings.dev.potEnableTitle')}
              description={t('settings.dev.potEnableDesc')}
              saved={savedCard === 'potEnabled'}
              error={cardErrors.potEnabled}
            >
              <AppSwitch
                checked={settings.potEnabled}
                size="sm"
                onChange={(v) => void commitCard('potEnabled', (d) => ({ ...d, potEnabled: v }))}
              />
            </AppSettingCard>
          </div>

          <div className="flex flex-col gap-2.5">
            <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.dev.sabrSectionTitle')}</h2>

            {SHOW_DEV_SABR_SIMULATION && activeYtProf && (
              <AppSettingCard
                title={t('settings.dev.sabrToggleTitle')}
                description={t('settings.dev.sabrToggleDesc')}
                saved={savedCard === 'devSabr'}
                error={cardErrors.devSabr}
              >
                <AppSwitch
                  checked={Boolean(youtubeAuth?.sabrOnly)}
                  size="sm"
                  onChange={async (sabrOnly) => {
                    const res = await invokeCommand<ToggleSabrFlagRequest, AuthOperationResponse>('auth.set_sabr', {
                      platform: 'youtube',
                      profileId: activeYtProf.profileId,
                      sabrOnly,
                    })
                    updateAuthStatus('youtube', res.status)
                    flashSaved('devSabr')
                  }}
                />
              </AppSettingCard>
            )}

            <AppSettingCard
              icon={<Terminal className="size-4" />}
              title={t('settings.dev.customDiscoveryTitle')}
              description={t('settings.dev.customDiscoveryDesc')}
              saved={savedCard === 'devDiscovery'}
              error={cardErrors.devDiscovery}
              below={
                <div className="flex items-center gap-2">
                  <AppInput
                    size="sm"
                    label={t('settings.dev.customDiscoveryTitle')}
                    value={discoveryDraft}
                    onChange={setDiscoveryDraft}
                    className="flex-1 font-mono"
                  />
                  <AppButton
                    size="sm"
                    onClick={() =>
                      void commitCard('devDiscovery', (d) => ({ ...d, customDiscoveryArgs: discoveryDraft.trim() }))
                    }
                  >
                    {t('common.save')}
                  </AppButton>
                </div>
              }
            />

            <AppSettingCard
              icon={<Terminal className="size-4" />}
              title={t('settings.dev.customDownloadTitle')}
              description={t('settings.dev.customDownloadDesc')}
              saved={savedCard === 'devDownload'}
              error={cardErrors.devDownload}
              below={
                <div className="flex items-center gap-2">
                  <AppInput
                    size="sm"
                    label={t('settings.dev.customDownloadTitle')}
                    value={downloadDraft}
                    onChange={setDownloadDraft}
                    className="flex-1 font-mono"
                  />
                  <AppButton
                    size="sm"
                    onClick={async () => {
                      const res = await invokeCommand<ValidateCustomArgsRequest, CustomArgsValidationResult>(
                        'settings.validate_custom_args',
                        { discoveryArgs: discoveryDraft, downloadArgs: downloadDraft },
                      )
                      setArgsVal(res)
                      await commitCard('devDownload', (d) => ({ ...d, customDownloadArgs: downloadDraft.trim() }))
                    }}
                  >
                    {t('settings.dev.validateBtn')}
                  </AppButton>
                </div>
              }
            />
            {argsVal && argsVal.downloadWarnings.length > 0 && (
              <p className="text-xs text-[var(--caution)]">{argsVal.downloadWarnings.join(' · ')}</p>
            )}
          </div>

          <div className="flex flex-col gap-2.5">
            <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.dev.pathsTitle')}</h2>
            <AppSettingCard
              title={t('settings.dev.appRootLabel', { path: appRoot })}
              description={t('settings.dev.dataRootLabel', { path: dataRoot })}
            />
          </div>

          {isMockHost() && (
            <div className="flex flex-col gap-2.5">
              <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.dev.mockSectionTitle')}</h2>
              <AppSettingCard
                title={t('settings.dev.mockRateLimitTitle')}
                description={t('settings.dev.mockRateLimitDesc')}
              >
                <AppButton
                  size="sm"
                  onClick={() => {
                    triggerMockRateLimit()
                    navigateTo('tasks')
                  }}
                >
                  {t('settings.dev.mockTriggerBtn')}
                </AppButton>
              </AppSettingCard>
              <AppSettingCard
                title={t('settings.dev.mockWizardTitle')}
                description={t('settings.dev.mockWizardDesc')}
              >
                <AppButton size="sm" onClick={() => setWelcomeWizardOpen(true)}>
                  {t('settings.dev.mockOpenBtn')}
                </AppButton>
              </AppSettingCard>
            </div>
          )}
        </>
      )}
    </div>
  )
}
