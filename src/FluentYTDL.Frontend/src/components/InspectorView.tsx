import { useEffect, useState, type DragEvent } from 'react'
import { FileSearch2, FolderOpen, Upload } from 'lucide-react'
import type {
  ExportMediaReportRequest,
  ExportPathResponse,
  InspectMediaFileRequest,
  MediaInspectionReport,
  MediaStreamInspectionRecord,
  PickFileSystemRequest,
  PickFileSystemResponse,
} from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { presentInspectionConflict, presentRpcError } from '@/presentation/diagnostics'
import { enumLabel, languageName } from '@/presentation/enums'
import { formatBytes, formatClock, formatMbps } from '@/presentation/format'
import { taskPrimaryArtifact } from '@/presentation/tasks'
import { droppedFilePath, invokeCommand } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'
import { useTasksStore } from '@/stores/useTasksStore'
import { OpenDetachedButton } from '@/components/shell/OpenDetachedButton'
import {
  AppAccordion,
  AppButton,
  AppCard,
  AppDataTable,
  AppInfoBar,
  AppPopover,
  AppPopoverClose,
  AppPopoverContent,
  AppPopoverTrigger,
  AppThumbnail,
  showToast,
  type TableColumn,
} from '@/components/facade'

type StreamRow = MediaStreamInspectionRecord & { key: string }

function basename(path: string): string {
  return path.split(/[\\/]/).pop() || path
}

function dirname(path: string): string {
  const parts = path.split(/[\\/]/)
  parts.pop()
  return parts.join('\\') || path
}

function hdrLabel(transfer: string | null | undefined): string {
  if (!transfer) return ''
  if (transfer === 'smpte2084') return enumLabel('DynamicRangeKind', 'hdr10')
  if (transfer === 'arib-std-b67') return enumLabel('DynamicRangeKind', 'hlg')
  return transfer.toUpperCase()
}

export function InspectorView({ detached = false }: { detached?: boolean }) {
  const { t } = useI18n()
  const pendingInspectFile = useAppStore((s) => s.pendingInspectFile)
  const setPendingInspectFile = useAppStore((s) => s.setPendingInspectFile)
  const tasks = useTasksStore((s) => s.tasks)

  const [report, setReport] = useState<MediaInspectionReport | null>(null)
  const [loading, setLoading] = useState(false)
  const [errorText, setErrorText] = useState<string | null>(null)
  const [dragOver, setDragOver] = useState(false)

  async function inspectPath(filePath: string) {
    setLoading(true)
    setErrorText(null)
    try {
      const res = await invokeCommand<InspectMediaFileRequest, MediaInspectionReport>('media.inspect', { filePath })
      setReport(res)
    } catch (err) {
      setErrorText(presentRpcError(err))
    } finally {
      setLoading(false)
    }
  }

  useEffect(() => {
    if (!pendingInspectFile) return
    const path = pendingInspectFile
    setPendingInspectFile(null)
    void inspectPath(path)
  }, [pendingInspectFile, setPendingInspectFile])

  async function pickLocalFile() {
    try {
      const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
        mode: 'open_file',
        title: t('inspector.pickFile'),
        initialDirectory: null,
        filter: null,
        defaultFileName: null,
      })
      if (!picked.cancelled && picked.selectedPath) {
        await inspectPath(picked.selectedPath)
      }
    } catch (err) {
      setErrorText(presentRpcError(err))
    }
  }

  async function exportReport() {
    if (!report) return
    try {
      const picked = await invokeCommand<PickFileSystemRequest, PickFileSystemResponse>('dialog.pick_fs', {
        mode: 'save_file',
        title: t('inspector.exportTitle'),
        initialDirectory: null,
        filter: 'JSON (*.json)|*.json',
        defaultFileName: 'media-inspection.json',
      })
      if (picked.cancelled || !picked.selectedPath) return
      const res = await invokeCommand<ExportMediaReportRequest, ExportPathResponse>('media.export_report', {
        mediaFilePath: report.filePath,
        outputJsonPath: picked.selectedPath,
      })
      showToast(t('inspector.exportSuccess', { path: res.outputPath }), 'success')
    } catch (err) {
      showToast(presentRpcError(err), 'critical')
    }
  }

  async function onDrop(e: DragEvent<HTMLElement>) {
    e.preventDefault()
    setDragOver(false)
    const file = e.dataTransfer.files[0]
    if (!file) return
    const path = await droppedFilePath(file).catch(() => null)
    if (path) await inspectPath(path)
    else setErrorText(t('inspector.dropPathUnavailable'))
  }

  const completedChoices = tasks
    .filter((x) => x.status === 'completed' && taskPrimaryArtifact(x)?.existsOnDisk)
    .map((x) => ({
      id: x.id,
      title: x.title,
      path: taskPrimaryArtifact(x)!.fullPath,
    }))

  const primaryVideo = report?.streams.find((s) => s.codecType === 'video' && !s.attachedPic) ?? null
  const audioStreams = report?.streams.filter((s) => s.codecType === 'audio') ?? []
  const subtitleStreams = report?.streams.filter((s) => s.codecType === 'subtitle') ?? []
  const conflictMessages = (report?.conflicts ?? []).map((c) => presentInspectionConflict(c))
  const tagEntries = Object.entries(report?.tags ?? {})

  const streamRows: StreamRow[] = (report?.streams ?? []).map((s) => ({ ...s, key: String(s.index) }))
  const streamColumns: TableColumn<StreamRow>[] = [
    { key: 'index', header: t('inspector.colIndex'), mono: true, render: (r) => r.index },
    { key: 'codecType', header: t('inspector.colType'), render: (r) => r.codecType },
    { key: 'codecName', header: t('inspector.colCodec'), mono: true, render: (r) => r.codecName.toUpperCase() },
    {
      key: 'res',
      header: t('inspector.colResolution'),
      render: (r) => (r.width && r.height ? `${r.width}×${r.height}` : '—'),
    },
    {
      key: 'info',
      header: t('inspector.colInfo'),
      render: (r) =>
        r.codecType === 'audio' && r.sampleRate
          ? t('inspector.audioChannelRate', { rate: r.sampleRate, ch: r.channels ?? 2 })
          : hdrLabel(r.colorTransfer) || r.pixelFormat || '—',
    },
    {
      key: 'lang',
      header: t('inspector.colLang'),
      render: (r) => (r.language ? languageName(r.language) : '—'),
    },
  ]

  return (
    <section
      className="mx-auto flex w-full max-w-[1120px] flex-1 flex-col gap-6"
      onDragOver={(e) => {
        e.preventDefault()
        setDragOver(true)
      }}
      onDragLeave={() => setDragOver(false)}
      onDrop={(e) => void onDrop(e)}
    >
      <div className="flex items-center justify-between gap-3">
        <h1 className="app-title">{t('inspector.title')}</h1>
        {!detached && <OpenDetachedButton route="inspector" />}
      </div>

      {errorText && (
        <AppInfoBar
          tone="critical"
          message={errorText}
          dismissible
          onDismiss={() => setErrorText(null)}
        />
      )}

      {loading ? (
        <div className="space-y-4" aria-busy="true">
          <div className="h-28 animate-pulse app-inset bg-[var(--muted)]" />
          <div className="grid grid-cols-2 gap-3 sm:grid-cols-3">
            {Array.from({ length: 6 }).map((_, i) => (
              <div key={i} className="h-20 animate-pulse app-inset bg-[var(--muted)]" />
            ))}
          </div>
        </div>
      ) : !report ? (
        <div className="flex min-h-[320px] flex-1 flex-col">
          <AppCard
            className={`flex flex-col items-center gap-4 border-dashed! border-[var(--border-strong)]! flex-1 justify-center p-14 text-center transition-all ${
              dragOver ? 'ring-2 ring-[var(--accent)]' : ''
            }`}
          >
            <div className="grid size-16 place-items-center rounded-full bg-[var(--accent-soft)] text-[var(--accent-text)]">
              <Upload className="size-6" aria-hidden="true" />
            </div>
            <div className="space-y-1">
              <h2 className="text-[17px] font-semibold text-[var(--text-1)]">{t('inspector.dropTitle')}</h2>
              <p className="text-[12px] text-[var(--text-2)]">{t('inspector.dropDesc')}</p>
            </div>
            <div className="flex flex-wrap items-center justify-center gap-3 pt-1">
              <AppButton variant="accent" icon={<FolderOpen className="size-4" />} onClick={() => void pickLocalFile()}>
                {t('inspector.pickFile')}
              </AppButton>

              <AppPopover from="bottom">
                <AppPopoverTrigger className="h-9! px-4! text-[14px]!">
                  <FileSearch2 className="size-4" aria-hidden="true" />
                  <span>{t('inspector.pickFromCompleted')}</span>
                </AppPopoverTrigger>
                <AppPopoverContent side="bottom" align="center" className="w-[360px] p-4">
                  <div className="mb-2.5 text-[14px] font-semibold">{t('inspector.pickCompletedTitle')}</div>
                  {completedChoices.length === 0 ? (
                    <p className="py-4 text-center text-[12px] text-[var(--text-2)]">{t('inspector.noCompletedFiles')}</p>
                  ) : (
                    <div className="flex max-h-[260px] flex-col gap-1.5 overflow-y-auto">
                      {completedChoices.map((c) => (
                        <button
                          key={c.id}
                          type="button"
                          onClick={() => void inspectPath(c.path)}
                          className="flex cursor-pointer flex-col app-inset border border-[var(--border)] bg-current/[0.03] px-3 py-2 text-left transition hover:bg-current/[0.08]"
                        >
                          <span className="truncate text-[12px] font-medium">{c.title}</span>
                          <span className="truncate text-[12px] opacity-65">{c.path}</span>
                        </button>
                      ))}
                    </div>
                  )}
                  <div className="mt-3 flex justify-end">
                    <AppPopoverClose variant="quiet">{t('common.close')}</AppPopoverClose>
                  </div>
                </AppPopoverContent>
              </AppPopover>
            </div>
          </AppCard>
        </div>
      ) : (
        <div className="flex flex-col gap-4">
          <AppCard className="p-5">
            <div className="flex flex-wrap items-center gap-4">
              <AppThumbnail src={null} width={150} />
              <div className="min-w-0 flex-1 space-y-1.5">
                <h2 className="truncate text-[17px] font-semibold text-[var(--text-1)]">{basename(report.filePath)}</h2>
                <div className="flex flex-wrap items-center gap-2 text-[12px] text-[var(--text-2)]">
                  <span className="truncate">{dirname(report.filePath)}</span>
                  <span className="tabular-nums">· {formatBytes(report.fileSizeBytes)}</span>
                </div>
                {conflictMessages.length === 0 ? (
                  <AppInfoBar tone="success" compact message={t('inspector.integrityOk')} />
                ) : (
                  <AppInfoBar
                    tone="caution"
                    title={t('inspector.integrityNoticeTitle')}
                    message={conflictMessages.join(' · ')}
                  />
                )}
              </div>
              <div className="flex shrink-0 items-center gap-2">
                <AppButton size="sm" onClick={() => setReport(null)}>{t('inspector.inspectAnother')}</AppButton>
                <AppButton size="sm" variant="subtle" onClick={() => void exportReport()}>
                  {t('inspector.exportReport')}
                </AppButton>
              </div>
            </div>
          </AppCard>

          <AppCard className="grid grid-cols-2 gap-px overflow-hidden bg-[var(--divider)]! sm:grid-cols-3">
            <div className="bg-[var(--card)] px-4 py-3.5">
              <div className="text-[12px] text-[var(--text-2)]">{t('inspector.factVideo')}</div>
              <div className="mt-1 text-[16px] font-semibold text-[var(--text-1)]">
                {primaryVideo
                  ? primaryVideo.effectiveShortEdge || primaryVideo.height
                    ? t('inspector.videoStreamSummary', { tier: primaryVideo.effectiveShortEdge ?? primaryVideo.height ?? 0 })
                    : primaryVideo.codecName.toUpperCase()
                  : t('inspector.noVideoStream')}
              </div>
              {primaryVideo && (
                <div className="mt-0.5 text-[12px] text-[var(--text-2)]">
                  {[
                    primaryVideo.codecName.toUpperCase(),
                    primaryVideo.width && primaryVideo.height ? `${primaryVideo.width}×${primaryVideo.height}` : '',
                    hdrLabel(primaryVideo.colorTransfer),
                  ]
                    .filter(Boolean)
                    .join(' · ')}
                </div>
              )}
            </div>

            <div className="bg-[var(--card)] px-4 py-3.5">
              <div className="text-[12px] text-[var(--text-2)]">{t('inspector.factAudio')}</div>
              <div className="mt-1 text-[16px] font-semibold text-[var(--text-1)]">
                {audioStreams.length > 0
                  ? t('inspector.audioTrackCount', { count: audioStreams.length })
                  : t('inspector.noAudioStream')}
              </div>
              {audioStreams.length > 0 && (
                <div className="mt-0.5 truncate text-[12px] text-[var(--text-2)]">
                  {[...new Set(audioStreams.map((a) => languageName(a.language)))].join(' · ')}
                </div>
              )}
            </div>

            <div className="bg-[var(--card)] px-4 py-3.5">
              <div className="text-[12px] text-[var(--text-2)]">{t('inspector.factSubtitles')}</div>
              <div className="mt-1 text-[16px] font-semibold text-[var(--text-1)]">
                {subtitleStreams.length > 0
                  ? t('inspector.subTrackCount', { count: subtitleStreams.length })
                  : t('inspector.noSubStream')}
              </div>
              {subtitleStreams.length > 0 && (
                <div className="mt-0.5 truncate text-[12px] text-[var(--text-2)]">
                  {[...new Set(subtitleStreams.map((s) => languageName(s.language)))].join(' · ')}
                </div>
              )}
            </div>

            <div className="bg-[var(--card)] px-4 py-3.5">
              <div className="text-[12px] text-[var(--text-2)]">{t('inspector.factDuration')}</div>
              <div className="mt-1 text-[16px] font-semibold text-[var(--text-1)] tabular-nums">
                {formatClock(report.durationSeconds)}
              </div>
              <div className="mt-0.5 text-[12px] text-[var(--text-2)]">
                {report.chapterCount > 0
                  ? t('inspector.chaptersSummary', { count: report.chapterCount })
                  : t('inspector.noChapters')}
              </div>
            </div>

            <div className="bg-[var(--card)] px-4 py-3.5">
              <div className="text-[12px] text-[var(--text-2)]">{t('inspector.factCover')}</div>
              <div className="mt-1 text-[16px] font-semibold text-[var(--text-1)]">
                {report.embeddedPictureCount > 0 ? t('inspector.coverEmbedded') : t('inspector.coverNone')}
              </div>
              {report.embeddedPictureCount > 0 && (
                <div className="mt-0.5 text-[12px] text-[var(--text-2)]">
                  {t('inspector.coverCount', { count: report.embeddedPictureCount })}
                </div>
              )}
            </div>

            <div className="bg-[var(--card)] px-4 py-3.5">
              <div className="text-[12px] text-[var(--text-2)]">{t('inspector.factContainer')}</div>
              <div className="mt-1 truncate text-[16px] font-semibold text-[var(--text-1)]">{report.containerFormat}</div>
              {report.bitRate && (
                <div className="mt-0.5 text-[12px] text-[var(--text-2)] tabular-nums">{formatMbps(report.bitRate / 1000)}</div>
              )}
            </div>
          </AppCard>

          <AppDataTable columns={streamColumns} rows={streamRows} />

          {tagEntries.length > 0 && (
            <AppAccordion
              defaultValue={['tags']}
              items={[
                {
                  value: 'tags',
                  title: t('inspector.tagsTitle', { count: tagEntries.length }),
                  content: (
                    <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                      {tagEntries.map(([k, v]) => (
                        <div key={k} className="rounded-lg border border-[var(--divider)] bg-[var(--card-alt)] px-3 py-2 text-[12px]">
                          <span className="font-mono font-semibold text-[var(--text-2)]">{k}: </span>
                          <span className="text-[var(--text-1)]">{v}</span>
                        </div>
                      ))}
                    </div>
                  ),
                },
              ]}
            />
          )}
        </div>
      )}
    </section>
  )
}
