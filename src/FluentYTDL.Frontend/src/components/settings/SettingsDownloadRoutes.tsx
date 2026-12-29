import { Cookie, Repeat, Route, UserRound, UserRoundX } from 'lucide-react'
import type { AppSettings, RouteIdentityKind, YtDlpChannelKind } from '@/contracts/generated'
import { YTDLP_CORES } from '@/domain/sabrAdapter'
import { useI18n } from '@/i18n'
import { enumLabel } from '@/presentation/enums'
import { chooseAccount } from '@/stores/accountActions'
import { useAppStore } from '@/stores/useAppStore'
import { AppSelect, AppSettingCard, AppSettingGroup, AppSwitch, type SelectOption } from '@/components/facade'
import { useSettingsContext } from './settingsContext'

const AUTO = 'auto'
const ROUTE_IDENTITIES: readonly RouteIdentityKind[] = ['guest', 'account']
type CoreOption = YtDlpChannelKind | typeof AUTO

/** Which way a video is tried first, and which yt-dlp core is used without and with an account. */
export function SettingsDownloadRoutes() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const youtubeAuth = useAppStore((s) => s.youtubeAuth)
  const { savedCard, cardErrors, commitCard } = useSettingsContext()

  if (!settings) return null

  const coreOptions: SelectOption<CoreOption>[] = [
    { value: AUTO, label: t('settings.cores.auto') },
    ...YTDLP_CORES.map((c) => ({ value: c, label: enumLabel('YtDlpChannelKind', c) })),
  ]
  const accounts = youtubeAuth?.profiles ?? []
  const activeAccount = accounts.find((p) => p.isActive) ?? accounts[0]

  const chooseCore = (key: 'guestCore' | 'accountCore', value: CoreOption) =>
    void commitCard(key, (d: AppSettings) => ({ ...d, [key]: value === AUTO ? null : value }))

  return (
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
  )
}
