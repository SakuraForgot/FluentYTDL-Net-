import { useRef, useState, type ChangeEvent } from 'react'
import { KeyRound, User } from 'lucide-react'
import type {
  AccountPlatformKind,
  AuthOperationResponse,
  ImportCookieTextRequest,
  OpenInteractiveAuthRequest,
  SwitchAccountProfileRequest,
} from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { presentCookieImportError, presentRpcError } from '@/presentation/diagnostics'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import {
  AppButton,
  AppDialog,
  AppInput,
  AppSelect,
  AppSettingCard,
  AppSwitch,
  showToast,
  type SelectOption,
} from '@/components/facade'
import { useSettingsContext } from './settingsContext'

const PLATFORMS: readonly AccountPlatformKind[] = ['youtube', 'x']

export function SettingsAccountSection() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const youtubeAuth = useAppStore((s) => s.youtubeAuth)
  const xAuth = useAppStore((s) => s.xAuth)
  const updateAuthStatus = useAppStore((s) => s.updateAuthStatus)

  const { savedCard, cardErrors, commitCard, flashSaved, setCardError, clearCardError } = useSettingsContext()

  const fileInputRef = useRef<HTMLInputElement>(null)
  const [filePlatform, setFilePlatform] = useState<AccountPlatformKind>('youtube')
  const [authBusy, setAuthBusy] = useState<string | null>(null)
  const [pasteOpen, setPasteOpen] = useState(false)
  const [pastePlatform, setPastePlatform] = useState<AccountPlatformKind>('youtube')
  const [pasteLabel, setPasteLabel] = useState('')
  const [pasteText, setPasteText] = useState('')
  const [pasteError, setPasteError] = useState<string | null>(null)

  if (!settings) return null

  function authOf(platform: AccountPlatformKind) {
    return platform === 'youtube' ? youtubeAuth : xAuth
  }

  function isSignedIn(platform: AccountPlatformKind) {
    const a = authOf(platform)
    return Boolean(a?.hasSavedCookie && a?.hasValidAuthMarker)
  }

  function activeProfile(platform: AccountPlatformKind) {
    const a = authOf(platform)
    return a?.profiles.find((p) => p.isActive) ?? a?.profiles[0] ?? null
  }

  async function openInteractive(platform: AccountPlatformKind) {
    const key = `acct-${platform}`
    setAuthBusy(key)
    clearCardError(key)
    try {
      const label = activeProfile(platform)?.label || t('settings.account.pasteAccountDefault')
      const res = await invokeCommand<OpenInteractiveAuthRequest, AuthOperationResponse>(
        'auth.open_interactive',
        { platform, accountLabel: label },
        { timeoutMs: 300_000 },
      )
      updateAuthStatus(platform, res.status)
      if (res.importResult && !res.importResult.success) {
        setCardError(key, presentCookieImportError(res.importResult))
      } else {
        flashSaved(key)
      }
    } catch (err) {
      setCardError(key, presentRpcError(err))
    } finally {
      setAuthBusy(null)
    }
  }

  async function switchProfile(platform: AccountPlatformKind, profileId: string) {
    const key = `acct-${platform}`
    clearCardError(key)
    try {
      const res = await invokeCommand<SwitchAccountProfileRequest, AuthOperationResponse>('auth.switch_profile', {
        platform,
        profileId,
      })
      updateAuthStatus(platform, res.status)
      flashSaved(key)
    } catch (err) {
      setCardError(key, presentRpcError(err))
    }
  }

  async function importCookies(platform: AccountPlatformKind, label: string, cookieText: string, cardKey: string) {
    clearCardError(cardKey)
    try {
      const res = await invokeCommand<ImportCookieTextRequest, AuthOperationResponse>('auth.import_cookies', {
        platform,
        accountLabel: label.trim() || t('settings.account.pasteAccountDefault'),
        cookieText,
      })
      updateAuthStatus(platform, res.status)
      if (res.importResult && !res.importResult.success) {
        const msg = presentCookieImportError(res.importResult)
        setCardError(cardKey, msg)
        setPasteError(msg)
        return false
      }
      flashSaved(cardKey)
      showToast(
        t('settings.account.importSuccessToast', {
          count: res.importResult?.importedCookieCount ?? res.status.cookieCount,
        }),
        'success',
      )
      return true
    } catch (err) {
      const msg = presentRpcError(err)
      setCardError(cardKey, msg)
      setPasteError(msg)
      return false
    }
  }

  async function onFileChange(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0]
    e.target.value = ''
    if (!file) return
    const text = await file.text()
    const label = activeProfile(filePlatform)?.label || t('settings.account.pasteAccountDefault')
    await importCookies(filePlatform, label, text, `import-${filePlatform}`)
  }

  return (
    <div className="flex flex-col gap-6">
      <input
        ref={fileInputRef}
        type="file"
        accept=".txt,text/plain"
        className="hidden"
        onChange={(e) => void onFileChange(e)}
      />

      {PLATFORMS.map((platform) => {
        const signed = isSignedIn(platform)
        const prof = activeProfile(platform)
        const profiles = authOf(platform)?.profiles ?? []
        const profOptions: SelectOption<string>[] = profiles.map((p) => ({ value: p.profileId, label: p.label }))
        const title = signed ? prof?.label || t('settings.account.pasteAccountDefault') : t('settings.account.statusNotSigned')
        const desc = signed
          ? platform === 'youtube'
            ? t('settings.account.statusValid')
            : t('settings.account.statusXValid')
          : t('settings.account.statusNotSignedDesc')

        return (
          <div key={platform} className="flex flex-col gap-2.5">
            <h2 className="text-sm font-semibold text-[var(--text-2)]">
              {platform === 'youtube' ? t('settings.account.youtubeGroup') : t('settings.account.xGroup')}
            </h2>

            <AppSettingCard
              icon={<User className="size-4" />}
              title={title}
              description={desc}
              saved={savedCard === `acct-${platform}`}
              error={cardErrors[`acct-${platform}`]}
            >
              {profOptions.length > 1 && prof && (
                <AppSelect
                  hideLabel
                  label={t('settings.account.activeProfile')}
                  options={profOptions}
                  value={prof.profileId}
                  onChange={(id) => void switchProfile(platform, id)}
                />
              )}
              <AppButton
                size="sm"
                variant={signed ? 'clear' : 'accent'}
                disabled={authBusy === `acct-${platform}`}
                onClick={() => void openInteractive(platform)}
              >
                {signed ? t('settings.account.reSignInBtn') : t('settings.account.signInBtn')}
              </AppButton>
            </AppSettingCard>

            <AppSettingCard
              icon={<KeyRound className="size-4" />}
              title={t('settings.account.importCardTitle')}
              description={t('settings.account.importCardDesc')}
              saved={savedCard === `import-${platform}`}
              error={cardErrors[`import-${platform}`]}
            >
              <AppButton
                size="sm"
                onClick={() => {
                  setFilePlatform(platform)
                  fileInputRef.current?.click()
                }}
              >
                {t('settings.account.importBtn')}
              </AppButton>
              <AppButton
                size="sm"
                variant="subtle"
                onClick={() => {
                  setPastePlatform(platform)
                  setPasteLabel(prof?.label || t('settings.account.pasteAccountDefault'))
                  setPasteText('')
                  setPasteError(null)
                  setPasteOpen(true)
                }}
              >
                {t('settings.account.pasteImportBtn')}
              </AppButton>
            </AppSettingCard>
          </div>
        )
      })}

      <AppSettingCard
        title={t('settings.account.guestTitle')}
        description={t('settings.account.guestDesc')}
        saved={savedCard === 'guest'}
        error={cardErrors.guest}
      >
        <AppSwitch
          checked={settings.temporaryAnonymousMode}
          size="sm"
          onChange={(v) => void commitCard('guest', (d) => ({ ...d, temporaryAnonymousMode: v }))}
        />
      </AppSettingCard>

      <AppDialog
        open={pasteOpen}
        onOpenChange={setPasteOpen}
        title={t('settings.account.pasteDialogTitle')}
        description={t('settings.account.pasteDialogDesc')}
        footer={
          <div className="flex justify-end gap-2">
            <AppButton size="sm" variant="subtle" onClick={() => setPasteOpen(false)}>
              {t('common.cancel')}
            </AppButton>
            <AppButton
              size="sm"
              variant="accent"
              onClick={async () => {
                const ok = await importCookies(pastePlatform, pasteLabel, pasteText, `import-${pastePlatform}`)
                if (ok) {
                  setPasteOpen(false)
                  setPasteText('')
                }
              }}
            >
              {t('common.save')}
            </AppButton>
          </div>
        }
      >
        <div className="flex flex-col gap-3 py-2">
          <AppInput
            size="sm"
            label={t('settings.account.pasteAccountLabel')}
            value={pasteLabel}
            onChange={setPasteLabel}
            className="w-full"
          />
          <textarea
            rows={5}
            value={pasteText}
            aria-label={t('settings.account.pasteInputLabel')}
            onChange={(e) => setPasteText(e.target.value)}
            className="w-full rounded-xl border border-current/15 bg-current/[0.04] p-3 font-mono text-xs outline-none focus:border-[var(--accent)]"
          />
          {pasteError && <p className="text-xs text-[var(--critical)]">{pasteError}</p>}
        </div>
      </AppDialog>
    </div>
  )
}
