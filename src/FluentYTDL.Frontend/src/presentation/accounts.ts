import type { AccountAuthStatus, AccountProfileRecord } from '@/contracts/generated'
import { t } from '@/i18n'
import { enumLabel } from './enums'

/** The account the downloads use. */
export function activeAccount(auth: AccountAuthStatus | null | undefined): AccountProfileRecord | null {
  return auth?.profiles.find((p) => p.isActive) ?? auth?.profiles[0] ?? null
}

export function needsSignIn(p: AccountProfileRecord, auth: AccountAuthStatus | null | undefined): boolean {
  return p.sessionState === 'sign_in_required' || (p.profileId === auth?.activeProfileId && !auth.hasValidAuthMarker)
}

/** One line on whether an account still works, and since when. */
export function accountStatusText(p: AccountProfileRecord, auth: AccountAuthStatus | null | undefined): string {
  if (p.sessionState === 'refreshing') return enumLabel('AccountSessionState', 'refreshing')
  if (needsSignIn(p, auth)) return enumLabel('AccountSessionState', 'sign_in_required')
  const label = enumLabel('AccountSessionState', p.sessionState)
  if (p.sessionState !== 'ready' || !p.lastRenewedAtUtc) return label

  const minutes = Math.floor((Date.now() - Date.parse(p.lastRenewedAtUtc)) / 60_000)
  const renewed =
    minutes < 1
      ? t('accounts.renewedNow')
      : minutes < 60
        ? t('accounts.renewedMinutes', { count: minutes })
        : minutes < 48 * 60
          ? t('accounts.renewedHours', { count: Math.floor(minutes / 60) })
          : t('accounts.renewedDays', { count: Math.floor(minutes / 1440) })
  return `${label} · ${renewed}`
}
