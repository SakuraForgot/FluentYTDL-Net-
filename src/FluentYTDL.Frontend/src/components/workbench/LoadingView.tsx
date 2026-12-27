// The page shown while a link is being read. For a single video it fills in the title and cover as soon as
// the host has them, in the same place where the finished page shows them.
import { useEffect, useState } from 'react'
import { AppCard, AppThumbnail } from '@/components/facade'
import type { VideoPreviewRequest, VideoPreviewResponse } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { invokeCommand } from '@/services/hostBridge'

export function LoadingView({ url }: { url: string | null }) {
  const { t } = useI18n()
  const [preview, setPreview] = useState<VideoPreviewResponse | null>(null)

  useEffect(() => {
    if (!url) return
    let current = true
    invokeCommand<VideoPreviewRequest, VideoPreviewResponse>('extract.preview', { url }, { timeoutMs: 8_000 })
      .then((res) => {
        if (current) setPreview(res)
      })
      .catch(() => {
        // Only a preview: the real request reports what is wrong with the link.
      })
    return () => {
      current = false
    }
  }, [url])

  return (
    <div className="mx-auto flex w-full max-w-[1120px] flex-col gap-5" aria-busy="true">
      <AppCard className="p-5">
        <div className="flex flex-wrap items-center gap-6">
          {preview?.thumbnailUrl ? (
            <AppThumbnail src={preview.thumbnailUrl} width={224} />
          ) : (
            <div className="aspect-video w-[224px] shrink-0 animate-pulse app-inset bg-[var(--muted)]" />
          )}
          {preview?.title ? (
            <div className="min-w-0 flex-1 space-y-2.5">
              <h2 className="line-clamp-2 text-[20px] leading-7 font-semibold text-[var(--text-1)]">{preview.title}</h2>
              <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-[12px] text-[var(--text-2)]">
                {preview.channelName && <span>{preview.channelName}</span>}
                <span role="status">{t('workbench.readingFormats')}</span>
              </div>
            </div>
          ) : (
            <div className="flex-1 space-y-3">
              <div className="h-6 w-2/3 animate-pulse rounded-lg bg-[var(--muted)]" />
              <div className="h-4 w-1/2 animate-pulse rounded-lg bg-[var(--muted)]" />
            </div>
          )}
        </div>
      </AppCard>
      <div className="h-11 w-96 animate-pulse rounded-full bg-[var(--muted)]" />
      <div className="h-24 animate-pulse app-inset bg-[var(--muted)]" />
      <div className="h-24 animate-pulse app-inset bg-[var(--muted)]" />
    </div>
  )
}
