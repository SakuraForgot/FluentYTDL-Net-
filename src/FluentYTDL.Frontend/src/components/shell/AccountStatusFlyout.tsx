import { useState, type ReactNode } from 'react'
import { Check, Globe, Plus, Settings2, ShieldCheck, UserRoundX } from 'lucide-react'
import type { AccountAuthStatus, AccountPlatformKind, AccountProfileRecord } from '@/contracts/generated'
import { AppButton, AppPopover, AppPopoverContent, AppPopoverTrigger } from '@/components/facade'
import { useI18n } from '@/i18n'
import { accountStatusText, activeAccount, needsSignIn } from '@/presentation/accounts'
import { enumLabel } from '@/presentation/enums'
import { signIn, chooseAccount, chooseGuest } from '@/stores/accountActions'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { AccountAvatar } from './AccountAvatar'

/** `pill`: in the title bar. `sidebar`: a full row at the foot of the side bar (`compact`: only the avatar). */
export function AccountStatusFlyout({ place = 'pill', compact = false }: { place?: 'pill' | 'sidebar'; compact?: boolean }) {
  const { t } = useI18n()
  const material = useSkinStore((s) => s.material)
  const settings = useAppStore((s) => s.settings)
  const youtubeAuth = useAppStore((s) => s.youtubeAuth)
  const xAuth = useAppStore((s) => s.xAuth)
  const potStatus = useAppStore((s) => s.potStatus)
  const navigateTo = useAppStore((s) => s.navigateTo)
  const requestCookieImport = useAppStore((s) => s.requestCookieImport)
  const [open, setOpen] = useState(false)

  const youtubeAccount = activeAccount(youtubeAuth)
  const isGuest = Boolean(settings?.temporaryAnonymousMode && youtubeAccount)
  const shown = youtubeAccount ?? activeAccount(xAuth)
  const shownAuth = youtubeAccount ? youtubeAuth : xAuth
  const expired = shown !== null && needsSignIn(shown, shownAuth)
  const potOk = Boolean(potStatus?.serverRunning && potStatus?.denoReady)

  const name = isGuest ? t('nav.accountGuest') : (shown?.label ?? t('nav.accountNotSignedIn'))
  const status = isGuest
    ? t('accountFlyout.guestActive')
    : shown
      ? accountStatusText(shown, shownAuth)
      : t('accountFlyout.signInHint')
  const dot = isGuest || expired ? 'bg-amber-500' : shown ? 'bg-emerald-500' : 'bg-current/40'

  function close(then: () => void) {
    setOpen(false)
    then()
  }

  function repair(p: AccountProfileRecord) {
    if (p.source === 'imported') requestCookieImport(p.platform, p.profileId)
    else void signIn(p.platform, p.profileId)
  }

  function renderPlatform(platform: AccountPlatformKind, auth: AccountAuthStatus | null) {
    const current = activeAccount(auth)
    return (
      <section aria-label={enumLabel('AccountPlatformKind', platform)}>
        <h3 className="px-2 pb-1 text-[12px] font-semibold text-[var(--text-2)]">{enumLabel('AccountPlatformKind', platform)}</h3>
        {auth?.profiles.map((p) => (
          <Row
            key={p.profileId}
            leading={<AccountAvatar account={p} />}
            title={p.label}
            detail={accountStatusText(p, auth)}
            warn={needsSignIn(p, auth)}
            checked={p === current && !(platform === 'youtube' && isGuest)}
            onClick={() => close(() => void chooseAccount(p))}
            action={
              needsSignIn(p, auth) && (
                <AppButton size="sm" variant="tinted" onClick={() => close(() => repair(p))}>
                  {p.source === 'imported' ? t('accounts.updateCookies') : t('accounts.signIn')}
                </AppButton>
              )
            }
          />
        ))}
        {platform === 'youtube' && current && (
          <Row
            leading={<Symbol><UserRoundX className="size-4" /></Symbol>}
            title={t('accountFlyout.guest')}
            detail={t('accountFlyout.guestDesc')}
            checked={isGuest}
            onClick={() => close(() => void chooseGuest())}
          />
        )}
        <Row
          leading={<Symbol><Plus className="size-4" /></Symbol>}
          title={current ? t('accounts.add') : t('accountFlyout.signInTo', { site: enumLabel('AccountPlatformKind', platform) })}
          onClick={() => close(() => void signIn(platform))}
        />
      </section>
    )
  }

  return (
    <AppPopover open={open} onOpenChange={setOpen} from={place === 'sidebar' ? 'bottom' : 'top'}>
      <AppPopoverTrigger
        aria-label={place === 'sidebar' ? `${name}, ${status}` : undefined}
        data-plain={place === 'sidebar' ? '' : undefined}
        className={
          place === 'sidebar'
            ? `h-14! w-full! gap-3! rounded-(--radius-control)! border-transparent! bg-transparent! font-normal! hover:bg-[var(--hover-pill)]! ${compact ? 'justify-center! px-0!' : 'justify-start! px-2!'}`
            : material === 'fluent'
              ? 'h-8! max-w-[220px] border-transparent! bg-transparent! px-3! text-[14px]! hover:bg-[var(--hover)]!'
              : 'h-[34px]! max-w-[220px] items-center! justify-center! px-3! text-[14px]! leading-none!'
        }
      >
        <span className="relative shrink-0">
          <AccountAvatar
            account={isGuest ? null : shown}
            className={place === 'sidebar' ? 'size-8 text-[14px]' : 'size-[22px] text-[12px]'}
          />
          <span
            aria-hidden="true"
            className={`absolute -right-0.5 -bottom-0.5 rounded-full border-2 border-[var(--stage)] ${place === 'sidebar' ? 'size-3' : 'size-2.5'} ${dot}`}
          />
        </span>
        {place === 'pill' && <span className="truncate">{name}</span>}
        {place === 'sidebar' && !compact && (
          <span className="min-w-0 flex-1 text-left">
            <span className="block truncate text-[14px] leading-5 text-[var(--text-1)]">{name}</span>
            <span className="block truncate text-[12px] leading-[18px] text-[var(--text-2)]">{status}</span>
          </span>
        )}
      </AppPopoverTrigger>

      <AppPopoverContent
        side={place === 'sidebar' ? 'top' : 'bottom'}
        align={place === 'sidebar' ? 'start' : 'end'}
        over="edge"
        className="w-[340px] p-2"
      >
        <div className="flex max-h-[min(560px,calc(100vh-120px))] flex-col">
          <div className="flex min-h-0 flex-col gap-3 overflow-y-auto pt-1">
            {renderPlatform('youtube', youtubeAuth)}
            {renderPlatform('x', xAuth)}
          </div>
          <div className="mt-2 flex shrink-0 items-center gap-3 border-t border-current/10 pt-2 pl-2 text-[12px] text-[var(--text-2)]">
            <span className={`flex shrink-0 items-center gap-1.5 whitespace-nowrap ${potOk ? '' : 'text-[var(--caution)]'}`}>
              <ShieldCheck className="size-3.5" />
              {potOk ? t('accountFlyout.verificationOk') : t('accountFlyout.verificationIssue')}
            </span>
            <span className="flex min-w-0 items-center gap-1.5">
              <Globe className="size-3.5 shrink-0" />
              <span className="truncate">{enumLabel('ProxyModeKind', settings?.proxyMode ?? 'system')}</span>
            </span>
            <AppButton
              size="sm"
              variant="subtle"
              className="ml-auto"
              icon={<Settings2 className="size-4" />}
              onClick={() => close(() => navigateTo('settings', 'account'))}
            >
              {t('accountFlyout.manage')}
            </AppButton>
          </div>
        </div>
      </AppPopoverContent>
    </AppPopover>
  )
}

function Symbol({ children }: { children: ReactNode }) {
  return <span className="grid size-8 shrink-0 place-items-center rounded-full bg-current/[0.08] text-[var(--text-2)]">{children}</span>
}

function Row({
  leading,
  title,
  detail,
  warn = false,
  checked,
  action,
  onClick,
}: {
  leading: ReactNode
  title: string
  detail?: string
  warn?: boolean
  /** Undefined for a row that is an action and not a choice. */
  checked?: boolean
  action?: ReactNode
  onClick: () => void
}) {
  return (
    <div className="app-inset flex items-center pr-2 transition-colors duration-[83ms] hover:bg-current/[0.06]">
      <button
        type="button"
        aria-pressed={checked}
        onClick={onClick}
        className="flex min-h-12 min-w-0 flex-1 cursor-pointer items-center gap-3 rounded-[inherit] px-2 py-1.5 text-left focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-[var(--accent)]"
      >
        {leading}
        <span className="min-w-0 flex-1">
          <span className={`block truncate text-[14px] leading-5 ${checked ? 'font-semibold' : ''}`}>{title}</span>
          {detail && (
            <span className={`block truncate text-[12px] leading-[18px] ${warn ? 'text-[var(--caution)]' : 'text-[var(--text-2)]'}`}>{detail}</span>
          )}
        </span>
        {checked && !action && <Check className="size-4 shrink-0 text-[var(--accent-text)]" />}
      </button>
      {action}
    </div>
  )
}
