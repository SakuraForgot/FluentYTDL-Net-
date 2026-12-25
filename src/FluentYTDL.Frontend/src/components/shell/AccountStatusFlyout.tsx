import { ChevronRight, Globe, ShieldCheck } from 'lucide-react'
import { useAppStore } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { enumLabel } from '@/presentation/enums'
import {
  AppButton,
  AppPopover,
  AppPopoverClose,
  AppPopoverContent,
  AppPopoverTrigger,
  AppSwitch,
  showToast,
} from '@/components/facade'
import { useState } from 'react'

export function AccountStatusFlyout() {
  const { t } = useI18n()
  const material = useSkinStore((s) => s.material)
  const settings = useAppStore((s) => s.settings)
  const youtubeAuth = useAppStore((s) => s.youtubeAuth)
  const xAuth = useAppStore((s) => s.xAuth)
  const potStatus = useAppStore((s) => s.potStatus)
  const navigateTo = useAppStore((s) => s.navigateTo)
  const saveSettings = useAppStore((s) => s.saveSettings)

  const [open, setOpen] = useState(false)
  const [guestBusy, setGuestBusy] = useState(false)

  const activeYtProfile = youtubeAuth?.profiles.find((p) => p.isActive) ?? youtubeAuth?.profiles[0] ?? null
  const activeXProfile = xAuth?.profiles.find((p) => p.isActive) ?? xAuth?.profiles[0] ?? null
  const isGuest = Boolean(settings?.temporaryAnonymousMode)
  const ytValid = Boolean(youtubeAuth?.hasSavedCookie && youtubeAuth?.hasValidAuthMarker)
  const ytNeedsReauth = Boolean(youtubeAuth?.hasSavedCookie && !youtubeAuth?.hasValidAuthMarker)
  const xValid = Boolean(xAuth?.hasSavedCookie && xAuth?.hasValidAuthMarker)
  const potOk = Boolean(potStatus?.serverRunning && potStatus?.denoReady)

  const pillLabel = isGuest
    ? t('nav.accountGuestTemp')
    : ytNeedsReauth
      ? t('nav.accountNeedsReauth')
      : ytValid
        ? t('nav.accountSignedIn', { name: activeYtProfile?.label || t('settings.account.pasteAccountDefault') })
        : t('nav.accountGuest')

  const dotWarn = isGuest || !ytValid
  const proxyText = enumLabel('ProxyModeKind', settings?.proxyMode ?? 'system')

  const ytStatusText = isGuest
    ? t('accountFlyout.guestActive')
    : ytNeedsReauth
      ? t('accountFlyout.reauthNeeded')
      : ytValid
        ? t('accountFlyout.signedInOk')
        : t('accountFlyout.notSignedIn')

  function openAccountSettings() {
    setOpen(false)
    navigateTo('settings', 'account')
  }

  async function toggleGuest(next: boolean) {
    if (!settings || guestBusy) return
    setGuestBusy(true)
    try {
      await saveSettings({ ...settings, temporaryAnonymousMode: next })
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    } finally {
      setGuestBusy(false)
    }
  }

  return (
    <AppPopover open={open} onOpenChange={setOpen} from="top">
      <AppPopoverTrigger
        className={
          material === 'fluent'
            ? 'h-8! max-w-[220px] border-transparent! bg-transparent! px-3! text-[13px]! hover:bg-[var(--hover)]!'
            : 'h-[34px]! max-w-[220px] items-center! justify-center! px-3.5! text-[13px]! leading-none!'
        }
      >
        <span
          className={`size-2 shrink-0 rounded-full ${
            dotWarn
              ? 'bg-amber-500 shadow-[0_0_0_2.5px_rgba(245,158,11,0.22)]'
              : 'bg-emerald-500 shadow-[0_0_0_2.5px_rgba(16,185,129,0.22)]'
          }`}
          aria-hidden="true"
        />
        <span className="truncate">{pillLabel}</span>
      </AppPopoverTrigger>

      <AppPopoverContent side="bottom" align="end" over="edge" className="w-[360px] p-4">
        <div className="flex flex-col gap-3">
          <div className="text-[14px] font-semibold">{t('accountFlyout.title')}</div>

          <div className="rounded-2xl border border-current/10 bg-current/[0.04] p-3">
            <div className="flex items-center gap-3">
              <span className="grid size-8 shrink-0 place-items-center rounded-full bg-[#007aff] text-[12px] font-bold text-white">
                {(activeYtProfile?.label?.[0] ?? 'Y').toUpperCase()}
              </span>
              <div className="min-w-0 flex-1">
                <div className="truncate text-[13px] font-semibold">
                  {activeYtProfile?.label || t('accountFlyout.youtube')}
                </div>
                <div className="truncate text-[12px] opacity-65">{ytStatusText}</div>
              </div>
              <AppButton size="sm" variant="subtle" onClick={openAccountSettings}>
                {ytValid ? t('accountFlyout.switchBtn') : t('accountFlyout.signInBtn')}
              </AppButton>
            </div>

            <div className="my-3 h-px bg-current/10" />

            <div className="flex items-center gap-3">
              <span className="grid size-8 shrink-0 place-items-center rounded-full bg-current/12 text-[12px] font-bold">
                {(activeXProfile?.label?.[0] ?? 'X').toUpperCase()}
              </span>
              <div className="min-w-0 flex-1">
                <div className="truncate text-[13px] font-semibold">
                  {activeXProfile?.label || t('accountFlyout.x')}
                </div>
                <div className="truncate text-[12px] opacity-65">
                  {xValid ? t('accountFlyout.xSignedInOk') : t('accountFlyout.notSignedIn')}
                </div>
              </div>
              <AppButton size="sm" variant="subtle" onClick={openAccountSettings}>
                {xValid ? t('accountFlyout.switchBtn') : t('accountFlyout.signInBtn')}
              </AppButton>
            </div>
          </div>

          {ytValid && settings && (
            <div className="flex items-center justify-between gap-3 rounded-2xl border border-current/10 bg-current/[0.04] px-3.5 py-2.5">
              <div className="min-w-0">
                <div className="text-[13px] font-medium">{t('settings.account.guestTitle')}</div>
                <div className="text-[12px] opacity-65">{t('settings.account.guestDesc')}</div>
              </div>
              <AppSwitch
                checked={isGuest}
                label=""
                size="sm"
                disabled={guestBusy}
                onChange={(v) => void toggleGuest(v)}
              />
            </div>
          )}

          <div className="grid grid-cols-2 gap-2">
            <div className="rounded-xl border border-current/10 bg-current/[0.04] px-3 py-2">
              <div className="flex items-center gap-1 text-[12px] opacity-65">
                <ShieldCheck className="size-3.5" />
                <span>{t('accountFlyout.verification')}</span>
              </div>
              <div className="mt-1 flex items-center gap-1.5 text-[13px] font-semibold">
                <span className={`size-2 rounded-full ${potOk ? 'bg-emerald-500' : 'bg-amber-500'}`} />
                <span className="truncate">{potOk ? t('accountFlyout.verificationOk') : t('accountFlyout.verificationIssue')}</span>
              </div>
            </div>

            <div className="rounded-xl border border-current/10 bg-current/[0.04] px-3 py-2">
              <div className="flex items-center gap-1 text-[12px] opacity-65">
                <Globe className="size-3.5" />
                <span>{t('accountFlyout.proxy')}</span>
              </div>
              <div className="mt-1 truncate text-[13px] font-semibold">{proxyText}</div>
            </div>
          </div>

          <AppPopoverClose variant="solid" onClick={openAccountSettings} className="w-full">
            <span>{t('accountFlyout.goSettings')}</span>
            <ChevronRight className="size-4" />
          </AppPopoverClose>
        </div>
      </AppPopoverContent>
    </AppPopover>
  )
}
