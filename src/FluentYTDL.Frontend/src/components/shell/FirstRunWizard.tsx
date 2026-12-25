import { Sparkles } from 'lucide-react'
import { useAppStore } from '@/stores/useAppStore'
import { useI18n } from '@/i18n'
import { AppDialog, AppDialogClose } from '@/components/facade'

export function FirstRunWizard() {
  const { t } = useI18n()
  const open = useAppStore((s) => s.welcomeWizardOpen)
  const setOpen = useAppStore((s) => s.setWelcomeWizardOpen)
  const completeWelcomeWizard = useAppStore((s) => s.completeWelcomeWizard)
  const defaultDownloadDir = useAppStore((s) => s.defaultDownloadDir)
  const settings = useAppStore((s) => s.settings)

  const dir = settings?.defaultPreset.outputDirectory || defaultDownloadDir

  return (
    <AppDialog
      open={open}
      onOpenChange={(next) => {
        if (!next) void completeWelcomeWizard()
        else setOpen(true)
      }}
      icon={<Sparkles className="size-6 text-[var(--accent-text)]" />}
      title={t('wizard.welcomeTitle')}
      description={t('wizard.step1Desc')}
      footer={
        <>
          <AppDialogClose onClick={() => void completeWelcomeWizard()}>
            {t('wizard.skipAll')}
          </AppDialogClose>
          <AppDialogClose variant="solid" onClick={() => void completeWelcomeWizard()}>
            {t('wizard.finish')}
          </AppDialogClose>
        </>
      }
    >
      <div className="space-y-2.5 text-[14px] opacity-85">
        <div className="app-inset border border-current/10 bg-current/[0.04] p-3">
          <div className="font-semibold">{t('wizard.step1Title')}</div>
          <div className="mt-0.5 text-[12px] opacity-75">{t('workbench.detectIdle')}</div>
        </div>
        <div className="app-inset border border-current/10 bg-current/[0.04] p-3">
          <div className="font-semibold">{t('wizard.step2Title')}</div>
          <div className="mt-0.5 text-[12px] opacity-75">{dir}</div>
        </div>
      </div>
    </AppDialog>
  )
}
