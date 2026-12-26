import { useEffect, useRef, useState, type ChangeEvent } from 'react'
import { Check, KeyRound, MoreHorizontal, Pencil, Plus, RefreshCw, LogIn, Trash2, UserRoundX } from 'lucide-react'
import type { AccountPlatformKind, AccountProfileRecord } from '@/contracts/generated'
import { AccountAvatar } from '@/components/shell/AccountAvatar'
import { useI18n } from '@/i18n'
import { accountStatusText, activeAccount, needsSignIn } from '@/presentation/accounts'
import { enumLabel } from '@/presentation/enums'
import { chooseAccount, deleteAccount, importCookies, renameAccount, renewAccount, signIn } from '@/stores/accountActions'
import { useAppStore } from '@/stores/useAppStore'
import {
  AppButton,
  AppDialog,
  AppDropdownMenu,
  AppDropdownMenuContent,
  AppDropdownMenuItem,
  AppDropdownMenuSeparator,
  AppDropdownMenuTrigger,
  AppInput,
  AppSettingCard,
  AppSettingGroup,
  AppSwitch,
} from '@/components/facade'
import { useSettingsContext } from './settingsContext'

const PLATFORMS: readonly AccountPlatformKind[] = ['youtube', 'x']

interface CookieImport {
  platform: AccountPlatformKind
  /** Set when an account imported earlier gets new cookies. */
  account: AccountProfileRecord | null
}

export function SettingsAccountSection() {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const youtubeAuth = useAppStore((s) => s.youtubeAuth)
  const xAuth = useAppStore((s) => s.xAuth)
  const cookieImportRequest = useAppStore((s) => s.cookieImportRequest)
  const clearCookieImportRequest = useAppStore((s) => s.clearCookieImportRequest)
  const { savedCard, cardErrors, commitCard } = useSettingsContext()

  const [importing, setImporting] = useState<CookieImport | null>(null)
  const [renaming, setRenaming] = useState<AccountProfileRecord | null>(null)
  const [deleting, setDeleting] = useState<AccountProfileRecord | null>(null)

  useEffect(() => {
    if (!cookieImportRequest) return
    const { platform, profileId } = cookieImportRequest
    const auth = platform === 'youtube' ? youtubeAuth : xAuth
    setImporting({ platform, account: auth?.profiles.find((p) => p.profileId === profileId) ?? null })
    clearCookieImportRequest()
  }, [cookieImportRequest, clearCookieImportRequest, youtubeAuth, xAuth])

  if (!settings) return null
  const isGuest = settings.temporaryAnonymousMode

  return (
    <div className="flex flex-col gap-8">
      {PLATFORMS.map((platform) => {
        const auth = platform === 'youtube' ? youtubeAuth : xAuth
        const current = activeAccount(auth)
        const site = enumLabel('AccountPlatformKind', platform)
        return (
          <AppSettingGroup
            key={platform}
            title={site}
            actions={
              <div className="flex items-center gap-2">
                <AppButton
                  size="sm"
                  variant="subtle"
                  icon={<KeyRound className="size-4" />}
                  onClick={() => setImporting({ platform, account: null })}
                >
                  {t('settings.account.importBtn')}
                </AppButton>
                {current && (
                  <AppButton size="sm" icon={<Plus className="size-4" />} onClick={() => void signIn(platform)}>
                    {t('accounts.add')}
                  </AppButton>
                )}
              </div>
            }
          >
            {auth?.profiles.map((p) => (
              <AccountRow
                key={p.profileId}
                account={p}
                status={accountStatusText(p, auth)}
                expired={needsSignIn(p, auth)}
                inUse={p === current && !(platform === 'youtube' && isGuest)}
                onRename={() => setRenaming(p)}
                onDelete={() => setDeleting(p)}
                onUpdateCookies={() => setImporting({ platform, account: p })}
              />
            ))}
            {!current && (
              <AppSettingCard
                className="app-account-row"
                icon={<AccountAvatar account={null} className="size-10 text-[16px]" />}
                title={t('nav.accountNotSignedIn')}
                description={platform === 'youtube' ? t('settings.account.youtubeSignInDesc') : t('settings.account.xSignInDesc')}
              >
                <AppButton size="sm" variant="accent" onClick={() => void signIn(platform)}>
                  {t('accountFlyout.signInTo', { site })}
                </AppButton>
              </AppSettingCard>
            )}
          </AppSettingGroup>
        )
      })}

      <AppSettingGroup>
        <AppSettingCard
          icon={<RefreshCw className="size-4" />}
          title={t('settings.account.autoRenewTitle')}
          description={t('settings.account.autoRenewDesc')}
          saved={savedCard === 'autoRenew'}
          error={cardErrors.autoRenew}
        >
          <AppSwitch
            checked={settings.autoRenewAccounts}
            size="sm"
            onChange={(v) => void commitCard('autoRenew', (d) => ({ ...d, autoRenewAccounts: v }))}
          />
        </AppSettingCard>
        <AppSettingCard
          icon={<UserRoundX className="size-4" />}
          title={t('settings.account.guestTitle')}
          description={t('settings.account.guestDesc')}
          saved={savedCard === 'guest'}
          error={cardErrors.guest}
        >
          <AppSwitch
            checked={isGuest}
            size="sm"
            onChange={(v) => void commitCard('guest', (d) => ({ ...d, temporaryAnonymousMode: v }))}
          />
        </AppSettingCard>
      </AppSettingGroup>

      {importing && <ImportDialog target={importing} onClose={() => setImporting(null)} />}
      {renaming && <RenameDialog account={renaming} onClose={() => setRenaming(null)} />}
      <AppDialog
        alert
        open={deleting !== null}
        onOpenChange={(open) => !open && setDeleting(null)}
        title={t('settings.account.deleteTitle', { name: deleting?.label ?? '' })}
        description={t('settings.account.deleteDesc')}
        footer={
          <div className="flex justify-end gap-2">
            <AppButton size="sm" variant="subtle" onClick={() => setDeleting(null)}>
              {t('common.cancel')}
            </AppButton>
            <AppButton
              size="sm"
              variant="danger"
              onClick={() => {
                if (deleting) void deleteAccount(deleting)
                setDeleting(null)
              }}
            >
              {t('settings.account.deleteConfirm')}
            </AppButton>
          </div>
        }
      />
    </div>
  )
}

function AccountRow({
  account,
  status,
  expired,
  inUse,
  onRename,
  onDelete,
  onUpdateCookies,
}: {
  account: AccountProfileRecord
  status: string
  expired: boolean
  inUse: boolean
  onRename: () => void
  onDelete: () => void
  onUpdateCookies: () => void
}) {
  const { t } = useI18n()
  const imported = account.source === 'imported'
  const signInAgain = () => (imported ? onUpdateCookies() : void signIn(account.platform, account.profileId))
  // The account's own name, once the user has given it another one.
  const ownName = account.displayName && account.displayName !== account.label ? account.displayName : account.handle

  return (
    <AppSettingCard
      className="app-account-row"
      icon={<AccountAvatar account={account} className="size-10 text-[16px]" />}
      title={account.label}
      description={ownName ? `${ownName} · ${status}` : status}
    >
      {expired ? (
        <AppButton size="sm" variant="accent" onClick={signInAgain}>
          {imported ? t('accounts.updateCookies') : t('settings.account.reSignInBtn')}
        </AppButton>
      ) : inUse ? (
        <span className="flex items-center gap-1.5 px-2 text-[14px] text-[var(--accent-text)]">
          <Check className="size-4" />
          {t('settings.account.inUse')}
        </span>
      ) : (
        <AppButton size="sm" onClick={() => void chooseAccount(account)}>
          {t('settings.account.use')}
        </AppButton>
      )}
      <AppDropdownMenu>
        <AppDropdownMenuTrigger
          aria-label={t('settings.account.moreFor', { name: account.label })}
          className="size-8! justify-center! px-0!"
        >
          <MoreHorizontal className="size-4" />
        </AppDropdownMenuTrigger>
        <AppDropdownMenuContent align="end">
          {!imported && (
            <AppDropdownMenuItem
              disabled={account.sessionState === 'refreshing'}
              onClick={() => void renewAccount(account)}
            >
              <RefreshCw className="mr-2.5 size-4" />
              {t('settings.account.renewNow')}
            </AppDropdownMenuItem>
          )}
          <AppDropdownMenuItem onClick={signInAgain}>
            {imported ? <KeyRound className="mr-2.5 size-4" /> : <LogIn className="mr-2.5 size-4" />}
            {imported ? t('accounts.updateCookies') : t('settings.account.reSignInBtn')}
          </AppDropdownMenuItem>
          <AppDropdownMenuItem onClick={onRename}>
            <Pencil className="mr-2.5 size-4" />
            {t('settings.account.rename')}
          </AppDropdownMenuItem>
          <AppDropdownMenuSeparator />
          <AppDropdownMenuItem destructive onClick={onDelete}>
            <Trash2 className="mr-2.5 size-4" />
            {t('settings.account.delete')}
          </AppDropdownMenuItem>
        </AppDropdownMenuContent>
      </AppDropdownMenu>
    </AppSettingCard>
  )
}

function RenameDialog({ account, onClose }: { account: AccountProfileRecord; onClose: () => void }) {
  const { t } = useI18n()
  const [name, setName] = useState(account.label)

  async function save() {
    if (await renameAccount(account, name.trim())) onClose()
  }

  return (
    <AppDialog
      open
      onOpenChange={(open) => !open && onClose()}
      title={t('settings.account.renameTitle')}
      description={account.displayName ? t('settings.account.renameDesc', { name: account.displayName }) : undefined}
      footer={
        <div className="flex justify-end gap-2">
          <AppButton size="sm" variant="subtle" onClick={onClose}>
            {t('common.cancel')}
          </AppButton>
          <AppButton size="sm" variant="accent" disabled={!name.trim() && !account.displayName} onClick={() => void save()}>
            {t('common.save')}
          </AppButton>
        </div>
      }
    >
      <div className="py-2">
        <AppInput
          size="sm"
          label={t('settings.account.pasteAccountLabel')}
          placeholder={account.displayName ?? undefined}
          value={name}
          onChange={setName}
          onEnter={() => void save()}
          className="w-full"
        />
      </div>
    </AppDialog>
  )
}

function ImportDialog({ target, onClose }: { target: CookieImport; onClose: () => void }) {
  const { t } = useI18n()
  const fileRef = useRef<HTMLInputElement>(null)
  const [name, setName] = useState(target.account?.label ?? '')
  const [text, setText] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  async function onFile(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0]
    e.target.value = ''
    if (!file) return
    setText(await file.text())
    setError(null)
  }

  async function save() {
    setBusy(true)
    const label = name.trim() || t('settings.account.importedDefault')
    const problem = await importCookies(target.platform, label, text, target.account?.profileId ?? null)
    setBusy(false)
    if (problem) setError(problem)
    else onClose()
  }

  return (
    <AppDialog
      open
      onOpenChange={(open) => !open && onClose()}
      title={
        target.account
          ? t('settings.account.updateTitle', { name: target.account.label })
          : t('settings.account.importTitle', { site: enumLabel('AccountPlatformKind', target.platform) })
      }
      description={t('settings.account.importDesc')}
      footer={
        <div className="flex justify-end gap-2">
          <AppButton size="sm" variant="subtle" onClick={onClose}>
            {t('common.cancel')}
          </AppButton>
          <AppButton size="sm" variant="accent" loading={busy} disabled={!text.trim()} onClick={() => void save()}>
            {t('common.save')}
          </AppButton>
        </div>
      }
    >
      <input ref={fileRef} type="file" accept=".txt,text/plain" className="hidden" onChange={(e) => void onFile(e)} />
      <div className="flex flex-col gap-3 py-2">
        {!target.account && (
          <AppInput
            size="sm"
            label={t('settings.account.pasteAccountLabel')}
            placeholder={t('settings.account.pasteAccountLabel')}
            value={name}
            onChange={setName}
            className="w-full"
          />
        )}
        <textarea
          rows={5}
          value={text}
          spellCheck={false}
          placeholder={t('settings.account.pastePlaceholder')}
          aria-label={t('settings.account.pasteInputLabel')}
          onChange={(e) => {
            setText(e.target.value)
            setError(null)
          }}
          className="app-inset w-full border border-current/15 bg-current/[0.04] p-3 font-mono text-[12px] outline-none focus:border-[var(--accent)]"
        />
        <AppButton size="sm" className="self-start" onClick={() => fileRef.current?.click()}>
          {t('settings.account.chooseFile')}
        </AppButton>
        {error && <p className="text-[12px] text-[var(--critical)]">{error}</p>}
      </div>
    </AppDialog>
  )
}
