// Asks before a list with more videos than the user's threshold is downloaded.
import { AppButton, AppInfoBar } from '@/components/facade'
import { useI18n } from '@/i18n'
import { useQuickDownloadStore } from '@/stores/useQuickDownloadStore'

export function ListSizePrompt() {
  const { t } = useI18n()
  const reading = useQuickDownloadStore((s) => s.reading)
  const prompt = useQuickDownloadStore((s) => s.prompts[0])
  const downloadAll = useQuickDownloadStore((s) => s.downloadAll)
  const openForPicking = useQuickDownloadStore((s) => s.openForPicking)
  const dismiss = useQuickDownloadStore((s) => s.dismiss)

  if (!prompt) return reading ? <AppInfoBar compact message={t('workbench.listReading')} /> : null

  const count = prompt.items.length
  return (
    <AppInfoBar
      tone="info"
      title={
        prompt.truncated
          ? t('workbench.listLargeTitleOver', { max: prompt.maxItems })
          : t('workbench.listLargeTitle', { count })
      }
      message={prompt.truncated ? t('workbench.listTruncated', { max: prompt.maxItems }) : prompt.text}
      dismissible
      onDismiss={() => dismiss(prompt.id)}
      actions={
        <>
          <AppButton size="sm" variant="accent" onClick={() => void downloadAll(prompt)}>
            {prompt.truncated ? t('workbench.listDownloadFirst', { count }) : t('workbench.listDownloadAll', { count })}
          </AppButton>
          <AppButton size="sm" onClick={() => openForPicking(prompt)}>
            {t('workbench.listPick')}
          </AppButton>
        </>
      }
    />
  )
}
