import { useEffect, useState } from 'react'
import { Gauge, Globe, Layers, RotateCw } from 'lucide-react'
import type { ProxyModeKind } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { enumLabel } from '@/presentation/enums'
import { useAppStore } from '@/stores/useAppStore'
import { AppButton, AppInput, AppSelect, AppSettingCard, showToast, type SelectOption } from '@/components/facade'
import { useSettingsContext } from './settingsContext'

function validateProxyInput(raw: string): boolean {
  const trimmed = raw.trim()
  if (!trimmed || /\s/.test(trimmed)) return false
  if (/^[a-zA-Z0-9.-]+:\d{1,5}$/.test(trimmed)) {
    const port = Number(trimmed.split(':').pop())
    return port >= 1 && port <= 65535
  }
  try {
    return Boolean(new URL(trimmed).hostname)
  } catch {
    return false
  }
}

export function SettingsNetworkSection() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const { savedCard, cardErrors, commitCard, setCardError, clearCardError } = useSettingsContext()

  const [proxyDraft, setProxyDraft] = useState('')

  useEffect(() => {
    setProxyDraft(settings?.proxyAddress ?? '')
  }, [settings?.proxyAddress])

  if (!settings) return null

  const proxyOptions: SelectOption<ProxyModeKind>[] = (['system', 'http', 'socks5', 'off'] as const).map((v) => ({
    value: v,
    label: enumLabel('ProxyModeKind', v),
  }))

  const proxyDesc =
    settings.proxyMode === 'system'
      ? t('settings.network.proxyDescSystem')
      : settings.proxyMode === 'off'
        ? t('settings.network.proxyDescOff')
        : t('settings.network.proxyDescCustom')

  const rateOptions: SelectOption<number>[] = [
    { value: 0, label: t('settings.network.rateUnlimited') },
    { value: 10240, label: t('settings.network.rateValue', { mbps: 10 }) },
    { value: 5120, label: t('settings.network.rateValue', { mbps: 5 }) },
    { value: 2048, label: t('settings.network.rateValue', { mbps: 2 }) },
  ]

  const fragOptions: SelectOption<number>[] = [1, 2, 4, 8].map((v) => ({ value: v, label: String(v) }))
  const retryOptions: SelectOption<number>[] = [3, 5, 10, 15].map((v) => ({ value: v, label: String(v) }))

  async function applyProxyAddress() {
    const trimmed = proxyDraft.trim()
    if (!validateProxyInput(trimmed)) {
      setCardError('proxyAddr', t('settings.network.proxyInvalidError'))
      return
    }
    clearCardError('proxyAddr')
    const ok = await commitCard('proxyAddr', (d) => ({ ...d, proxyAddress: trimmed }))
    if (ok) showToast(t('settings.network.proxyAppliedToast'), 'success')
  }

  return (
    <div className="flex flex-col gap-2.5">
      <h2 className="text-sm font-semibold text-[var(--text-2)]">{t('settings.network.groupTitle')}</h2>

      <AppSettingCard
        icon={<Globe className="size-4" />}
        title={t('settings.network.proxyTitle')}
        description={proxyDesc}
        saved={savedCard === 'proxyMode'}
        error={cardErrors.proxyMode}
      >
        <AppSelect
          hideLabel
          label={t('settings.network.proxyTitle')}
          options={proxyOptions}
          value={settings.proxyMode}
          onChange={(v) => void commitCard('proxyMode', (d) => ({ ...d, proxyMode: v }))}
        />
      </AppSettingCard>

      {(settings.proxyMode === 'http' || settings.proxyMode === 'socks5') && (
        <div className="pl-3 sm:pl-5">
          <AppSettingCard
            title={t('settings.network.proxyAddrTitle')}
            description={settings.proxyAddress ?? undefined}
            saved={savedCard === 'proxyAddr'}
            error={cardErrors.proxyAddr}
          >
            <AppInput
              size="sm"
              label={t('settings.network.proxyAddrLabel')}
              placeholder={t('settings.network.proxyAddrPlaceholder')}
              value={proxyDraft}
              onChange={setProxyDraft}
              onEnter={() => void applyProxyAddress()}
              className="w-52"
            />
            <AppButton size="sm" variant="accent" onClick={() => void applyProxyAddress()}>
              {t('settings.network.proxyApplyBtn')}
            </AppButton>
          </AppSettingCard>
        </div>
      )}

      <AppSettingCard
        icon={<Gauge className="size-4" />}
        title={t('settings.network.rateTitle')}
        description={t('settings.network.rateDesc')}
        saved={savedCard === 'rate'}
        error={cardErrors.rate}
      >
        <AppSelect
          hideLabel
          label={t('settings.network.rateTitle')}
          options={rateOptions}
          value={settings.perTaskRateLimitKiBps ?? 0}
          onChange={(v) => void commitCard('rate', (d) => ({ ...d, perTaskRateLimitKiBps: v > 0 ? v : null }))}
        />
      </AppSettingCard>

      <AppSettingCard
        icon={<Layers className="size-4" />}
        title={t('settings.network.fragTitle')}
        description={t('settings.network.fragDesc')}
        saved={savedCard === 'frag'}
        error={cardErrors.frag}
      >
        <AppSelect
          hideLabel
          label={t('settings.network.fragTitle')}
          options={fragOptions}
          value={settings.concurrentFragments}
          onChange={(v) => void commitCard('frag', (d) => ({ ...d, concurrentFragments: v }))}
        />
      </AppSettingCard>

      <AppSettingCard
        icon={<RotateCw className="size-4" />}
        title={t('settings.network.retryTitle')}
        description={t('settings.network.retryDesc')}
        saved={savedCard === 'retry'}
        error={cardErrors.retry}
      >
        <AppSelect
          hideLabel
          label={t('settings.network.retryTitle')}
          options={retryOptions}
          value={settings.retryBudget}
          onChange={(v) => void commitCard('retry', (d) => ({ ...d, retryBudget: v }))}
        />
      </AppSettingCard>
    </div>
  )
}
