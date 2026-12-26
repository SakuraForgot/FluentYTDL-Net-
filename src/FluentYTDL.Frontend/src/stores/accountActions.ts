import type {
  AccountPlatformKind,
  AccountProfileRecord,
  AuthOperationResponse,
  DeleteAccountProfileRequest,
  ImportCookieTextRequest,
  OpenInteractiveAuthRequest,
  RenameAccountProfileRequest,
  RenewAccountProfileRequest,
  SwitchAccountProfileRequest,
} from '@/contracts/generated'
import { showToast } from '@/components/facade'
import { t } from '@/i18n'
import { presentCookieImportError, presentRpcError } from '@/presentation/diagnostics'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from './useAppStore'

/** Typing a password and confirming on the phone takes a while. */
const SIGN_IN_TIMEOUT_MS = 30 * 60_000
const RENEW_TIMEOUT_MS = 180_000

async function call<TReq extends { platform: AccountPlatformKind }>(
  command: string,
  payload: TReq,
  timeoutMs?: number,
): Promise<AuthOperationResponse> {
  const res = await invokeCommand<TReq, AuthOperationResponse>(command, payload, timeoutMs ? { timeoutMs } : undefined)
  useAppStore.getState().updateAuthStatus(payload.platform, res.status)
  return res
}

async function setGuest(guest: boolean): Promise<void> {
  const { settings, saveSettings } = useAppStore.getState()
  if (settings && settings.temporaryAnonymousMode !== guest) {
    await saveSettings({ ...settings, temporaryAnonymousMode: guest })
  }
}

function fail(err: unknown): void {
  showToast(presentRpcError(err), 'critical')
}

/** Opens the sign-in window: for a new account, or to sign `profileId` in again. */
export async function signIn(platform: AccountPlatformKind, profileId: string | null = null): Promise<void> {
  const app = useAppStore.getState()
  if (app.signInOpen) return
  app.setSignInOpen(true)
  try {
    const res = await call<OpenInteractiveAuthRequest>('auth.open_interactive', { platform, profileId }, SIGN_IN_TIMEOUT_MS)
    if (res.nextStep === 'proxy_settings') {
      app.navigateTo('settings', 'network')
    } else if (res.nextStep === 'import_cookies') {
      app.requestCookieImport(platform)
    } else if (res.importResult && !res.importResult.success) {
      showToast(presentCookieImportError(res.importResult), 'critical')
    } else if (res.importResult && platform === 'youtube') {
      await setGuest(false)
    }
  } catch (err) {
    fail(err)
  } finally {
    app.setSignInOpen(false)
  }
}

export async function chooseAccount(p: AccountProfileRecord): Promise<void> {
  try {
    if (!p.isActive) {
      await call<SwitchAccountProfileRequest>('auth.switch_profile', { platform: p.platform, profileId: p.profileId })
    }
    if (p.platform === 'youtube') await setGuest(false)
  } catch (err) {
    fail(err)
  }
}

export async function chooseGuest(): Promise<void> {
  try {
    await setGuest(true)
  } catch (err) {
    fail(err)
  }
}

export async function renewAccount(p: AccountProfileRecord): Promise<void> {
  try {
    const res = await call<RenewAccountProfileRequest>(
      'auth.renew_profile',
      { platform: p.platform, profileId: p.profileId },
      RENEW_TIMEOUT_MS,
    )
    const now = res.status.profiles.find((x) => x.profileId === p.profileId)
    if (now?.sessionState === 'sign_in_required') showToast(t('accounts.renewSignIn', { name: p.label }), 'caution')
    else if (now?.sessionState === 'stale') showToast(t('accounts.renewFailed'), 'caution')
    else if (now?.lastRenewedAtUtc === p.lastRenewedAtUtc) showToast(t('accounts.renewBusy'), 'info')
    else showToast(t('accounts.renewDone', { name: p.label }), 'success')
  } catch (err) {
    fail(err)
  }
}

/** An empty name goes back to the one of the Google or X account. */
export async function renameAccount(p: AccountProfileRecord, label: string): Promise<boolean> {
  try {
    await call<RenameAccountProfileRequest>('auth.rename_profile', { platform: p.platform, profileId: p.profileId, label })
    return true
  } catch (err) {
    fail(err)
    return false
  }
}

export async function deleteAccount(p: AccountProfileRecord): Promise<void> {
  try {
    await call<DeleteAccountProfileRequest>('auth.delete_profile', { platform: p.platform, profileId: p.profileId })
    showToast(t('accounts.deleted', { name: p.label }), 'success')
  } catch (err) {
    fail(err)
  }
}

/** Returns the reason when the text was not accepted. `profileId` updates an account imported earlier. */
export async function importCookies(
  platform: AccountPlatformKind,
  label: string,
  cookieText: string,
  profileId: string | null = null,
): Promise<string | null> {
  try {
    const res = await call<ImportCookieTextRequest>('auth.import_cookies', { platform, accountLabel: label, cookieText, profileId })
    if (res.importResult && !res.importResult.success) return presentCookieImportError(res.importResult)
    showToast(t('settings.account.importSuccessToast', { count: res.importResult?.importedCookieCount ?? 0 }), 'success')
    return null
  } catch (err) {
    return presentRpcError(err)
  }
}
