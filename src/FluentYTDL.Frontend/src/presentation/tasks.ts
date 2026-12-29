import {
  DEGRADED_STATUS_DETAIL_PREFIX,
  type ArtifactManifestEntry,
  type DeliveryMode,
  type DynamicRangeKind,
  type ExecutionPlan,
  type QualityCheckResult,
  type TaskPostProcessKind,
  type TaskRecord,
  type VideoCodecFamily,
} from '../contracts/generated'
import { t, td } from '../i18n'
import type { QualityBadgeSpec } from './badges'

export type ProgressState = 'determinate' | 'indeterminate' | 'paused' | 'error'
import { dynamicRangeBadge, tierBadge, videoCodecBadge } from './badges'
import { presentDiagnosis, presentPostProcessWarning } from './diagnostics'
import { formatApproxBytes, formatBytes, formatPercent, formatRemaining, formatSpeed, formatWhen } from './format'

export type TaskGroup = 'active' | 'completed' | 'attention'

export function taskGroupOf(task: TaskRecord): TaskGroup {
  if (task.status === 'failed' || task.status === 'attention_needed') return 'attention'
  if (task.status === 'completed' || task.status === 'cancelled') return 'completed'
  return 'active'
}

export function taskPrimaryArtifact(task: TaskRecord): ArtifactManifestEntry | undefined {
  return task.artifacts.find((a) => a.kind === 'primary_media') ?? task.artifacts[0]
}

export function taskThumbnailUrl(task: TaskRecord): string | null {
  if (task.thumbnailUrl) return task.thumbnailUrl
  if (task.platform === 'youtube' && task.videoId) {
    return `https://i.ytimg.com/vi/${encodeURIComponent(task.videoId)}/mqdefault.jpg`
  }
  return null
}

function normalizeVideoCodecLabel(raw: string | null | undefined): VideoCodecFamily | null {
  if (!raw) return null
  const low = raw.toLowerCase()
  if (low.includes('av1') || low.includes('av01')) return 'av1'
  if (low.includes('vp9') || low.includes('vp09')) return 'vp9'
  if (low.includes('hevc') || low.includes('h.265') || low.includes('h265') || low.includes('hev1') || low.includes('hvc1')) return 'hevc'
  if (low.includes('avc') || low.includes('h.264') || low.includes('h264')) return 'avc1'
  return null
}

const MAX_PARSE_CACHE = 2000
const planBadgeCache = new Map<string, readonly QualityBadgeSpec[]>()
const intentBadgeCache = new Map<string, readonly QualityBadgeSpec[]>()
const planExtCache = new Map<string, string>()

export function taskPlanBadges(task: TaskRecord): QualityBadgeSpec[] {
  if (task.executionPlanJson) {
    const cached = planBadgeCache.get(task.executionPlanJson)
    if (cached) return [...cached]
    try {
      const out: QualityBadgeSpec[] = []
      const plan = JSON.parse(task.executionPlanJson) as {
        deliveryMode?: DeliveryMode
        video?: {
          enabled?: boolean
          selectedNominalTier?: number | null
          targetNominalTier?: number | null
          selectedCodecLabel?: string | null
          dynamicRange?: DynamicRangeKind | null
        }
        qualityCheck?: Partial<QualityCheckResult>
      }
      if (plan.deliveryMode === 'audio_only') {
        out.push({ key: 'mode', text: t('enum.DeliveryMode.audio_only'), tone: 'green' })
      } else if (plan.deliveryMode === 'subtitle_only') {
        out.push({ key: 'mode', text: t('enum.DeliveryMode.subtitle_only'), tone: 'orange' })
      } else if (plan.deliveryMode === 'cover_only') {
        out.push({ key: 'mode', text: t('enum.DeliveryMode.cover_only'), tone: 'gold' })
      } else if (plan.video?.enabled) {
        const tier = plan.video.selectedNominalTier ?? plan.video.targetNominalTier ?? 0
        const tb = tierBadge(tier)
        if (tb) out.push(tb)
        const dr = dynamicRangeBadge(plan.video.dynamicRange)
        if (dr) out.push(dr)
        const vc = videoCodecBadge(normalizeVideoCodecLabel(plan.video.selectedCodecLabel))
        if (vc) out.push(vc)
        if (plan.qualityCheck?.restriction) out.push({ key: 'restricted', text: t('tasks.badgeRestricted'), tone: 'orange' })
      }
      if (planBadgeCache.size >= MAX_PARSE_CACHE) planBadgeCache.clear()
      planBadgeCache.set(task.executionPlanJson, out)
      return out
    } catch {
      // ignore invalid stored plan JSON
    }
  }

  if (task.effectiveIntentJson) {
    const cached = intentBadgeCache.get(task.effectiveIntentJson)
    if (cached) return [...cached]
    try {
      const out: QualityBadgeSpec[] = []
      const intent = JSON.parse(task.effectiveIntentJson) as {
        deliveryMode?: DeliveryMode
        video?: { maxNominalTier?: number | null; preferredCodec?: VideoCodecFamily | null; preferHdr?: boolean }
      }
      if (intent.deliveryMode === 'audio_only') {
        out.push({ key: 'mode', text: t('enum.DeliveryMode.audio_only'), tone: 'green' })
      } else {
        if (intent.video?.maxNominalTier) {
          const tb = tierBadge(intent.video.maxNominalTier)
          if (tb) out.push(tb)
        }
        const vc = videoCodecBadge(intent.video?.preferredCodec)
        if (vc) out.push(vc)
      }
      if (intentBadgeCache.size >= MAX_PARSE_CACHE) intentBadgeCache.clear()
      intentBadgeCache.set(task.effectiveIntentJson, out)
      return out
    } catch {
      // ignore invalid stored intent JSON
    }
  }
  return []
}

export function isTaskFileMissing(task: TaskRecord): boolean {
  if (task.status !== 'completed') return false
  if (task.artifacts.length === 0) return false
  return !task.artifacts.some((a) => a.existsOnDisk)
}

export function taskExtensionLabel(task: TaskRecord): string {
  const art = taskPrimaryArtifact(task)
  if (art?.fullPath) {
    const dot = art.fullPath.lastIndexOf('.')
    if (dot >= 0 && dot < art.fullPath.length - 1) {
      return art.fullPath.slice(dot + 1).toUpperCase()
    }
  }
  if (task.executionPlanJson) {
    const cached = planExtCache.get(task.executionPlanJson)
    if (cached !== undefined) return cached
    try {
      const plan = JSON.parse(task.executionPlanJson) as { container?: { resolvedExtension?: string } }
      const ext = plan.container?.resolvedExtension ? plan.container.resolvedExtension.toUpperCase() : ''
      if (planExtCache.size >= MAX_PARSE_CACHE) planExtCache.clear()
      planExtCache.set(task.executionPlanJson, ext)
      return ext
    } catch {
      // ignore invalid stored plan JSON
    }
  }
  return ''
}

export function taskProgressState(task: TaskRecord): ProgressState | null {
  switch (task.status) {
    case 'queued':
    case 'extracting':
      return 'indeterminate'
    case 'postprocessing':
      return task.progressRatio > 0 ? 'determinate' : 'indeterminate'
    case 'downloading':
      return 'determinate'
    case 'paused':
    case 'interrupted':
      return 'paused'
    case 'failed':
    case 'attention_needed':
      return 'error'
    default:
      return null
  }
}

export interface TaskStreamView {
  key: string
  label: string
  value: string
  state: 'waiting' | 'active' | 'done'
}

/** One entry per stream, only when the task has several: a single stream is already the whole line above. */
export function taskStreamViews(task: TaskRecord): TaskStreamView[] {
  if (task.status !== 'downloading' && task.status !== 'paused') return []
  const streams = task.streams ?? []
  if (streams.length < 2 || !streams.some((s) => s.isStarted)) return []
  return streams.map((s) => ({
    key: `${s.kind}:${s.index ?? 0}`,
    label:
      s.kind === 'audio'
        ? s.index
          ? t('tasks.streamAudioIndexed', { index: s.index })
          : t('tasks.streamAudio')
        : t('tasks.streamVideo'),
    value: s.isFinished ? t('tasks.streamDone') : s.isStarted ? formatPercent(s.ratio) : t('tasks.streamWaiting'),
    state: s.isFinished ? 'done' : s.isStarted ? 'active' : 'waiting',
  }))
}

type TaskStepKey = 'download' | 'merge' | 'audio' | 'embed' | 'save'

export interface TaskStepView {
  key: TaskStepKey
  label: string
  state: 'waiting' | 'active' | 'done'
}

const STEP_OF_POST_PROCESS: Record<TaskPostProcessKind, TaskStepKey> = {
  merging: 'merge',
  extracting_audio: 'audio',
  normalizing_audio: 'audio',
  embedding_subtitles: 'embed',
  converting_subtitles: 'embed',
  embedding_thumbnail: 'embed',
  converting_thumbnail: 'embed',
  embedding_metadata: 'embed',
  moving_files: 'save',
}

const planStepCache = new Map<string, readonly TaskStepKey[]>()

function planSteps(planJson: string | null): readonly TaskStepKey[] {
  if (!planJson) return []
  const cached = planStepCache.get(planJson)
  if (cached) return cached
  let steps: TaskStepKey[] = []
  try {
    const plan = JSON.parse(planJson) as Partial<ExecutionPlan>
    if (plan.deliveryMode !== 'subtitle_only' && plan.deliveryMode !== 'cover_only') {
      const has = (key: string) => plan.postProcessSteps?.some((s) => s.stepKey === key) ?? false
      steps = ['download']
      if (has('merge_mux')) steps.push('merge')
      if (plan.cliSpec?.extractAudio || has('loudnorm_r128')) steps.push('audio')
      if (has('embed_cover_and_metadata') || has('embed_chapters') || plan.subtitles?.embed) steps.push('embed')
      steps.push('save')
    }
  } catch {
    // ignore invalid stored plan JSON
  }
  if (planStepCache.size >= MAX_PARSE_CACHE) planStepCache.clear()
  planStepCache.set(planJson, steps)
  return steps
}

/** What the task goes through from download to saved file; empty while it is not running. */
export function taskStepViews(task: TaskRecord): TaskStepView[] {
  if (task.status !== 'downloading' && task.status !== 'postprocessing') return []
  const steps = planSteps(task.executionPlanJson)
  let current = 0
  if (task.status === 'postprocessing') {
    const key = task.activePostProcessKind ? STEP_OF_POST_PROCESS[task.activePostProcessKind] : null
    // Work the plan did not list still belongs somewhere after the download.
    current = Math.max(1, key ? steps.indexOf(key) : 1)
  }
  return steps.map((key, i) => ({
    key,
    label: t(`tasks.step.${key}`),
    state: i < current ? 'done' : i === current ? 'active' : 'waiting',
  }))
}

const TELEMETRY_HOLD_MS = 8000
const MAX_TELEMETRY_HOLD_ENTRIES = 2000

interface TelemetryHoldEntry {
  speedBps: number | null
  speedAt: number
  etaSec: number | null
  etaAt: number
  doneBytes: number | null
  totalBytes: number | null
}

const telemetryHoldCache = new Map<string, TelemetryHoldEntry>()

export function presentTaskStatus(task: TaskRecord, queuePosition = 0): string {
  if (task.status !== 'downloading') {
    telemetryHoldCache.delete(task.id)
  }

  switch (task.status) {
    case 'downloading': {
      const streamsWaiting = !task.streams?.some((s) => s.isStarted)
      if (streamsWaiting && task.activeStreamKind === 'subtitle') return t('tasks.statusDownloadingSubtitles')
      if (streamsWaiting && task.activeStreamKind === 'cover') return t('tasks.statusDownloadingCover')

      const now = Date.now()
      const prev = telemetryHoldCache.get(task.id)

      let speedBps = task.speedBytesPerSec && task.speedBytesPerSec > 0 ? task.speedBytesPerSec : null
      let speedAt = now
      if (speedBps === null) {
        speedAt = prev?.speedAt ?? 0
        if (prev && now - prev.speedAt <= TELEMETRY_HOLD_MS) speedBps = prev.speedBps
      }

      // Sizes cover the whole task (all streams), so they only ever grow while it downloads.
      const totalBytes = task.totalBytes && task.totalBytes > 0 ? task.totalBytes : (prev?.totalBytes ?? null)
      const doneBytes =
        task.downloadedBytes === null ? (prev?.doneBytes ?? null) : Math.max(task.downloadedBytes, prev?.doneBytes ?? 0)

      let etaSec =
        task.etaSeconds !== null && (task.etaSeconds > 0 || (task.etaSeconds === 0 && task.progressRatio >= 0.95))
          ? task.etaSeconds
          : null
      let etaAt = now
      if (etaSec === null && speedBps !== null && totalBytes !== null && doneBytes !== null && totalBytes > doneBytes) {
        etaSec = Math.round((totalBytes - doneBytes) / speedBps)
      } else if (etaSec === null) {
        etaAt = prev?.etaAt ?? 0
        if (prev && prev.etaSec !== null && now - prev.etaAt <= TELEMETRY_HOLD_MS) {
          return finishDownloading(prev.etaSec - Math.floor((now - prev.etaAt) / 1000))
        }
      }

      if (telemetryHoldCache.size >= MAX_TELEMETRY_HOLD_ENTRIES && !telemetryHoldCache.has(task.id)) {
        telemetryHoldCache.clear()
      }
      telemetryHoldCache.set(task.id, { speedBps, speedAt, etaSec, etaAt, doneBytes, totalBytes })
      return finishDownloading(etaSec)

      function finishDownloading(eta: number | null): string {
        const pct = formatPercent(task.progressRatio)
        const speed = formatSpeed(speedBps)
        const done = formatBytes(doneBytes ?? (totalBytes ? totalBytes * task.progressRatio : 0))
        if (!totalBytes) return t('tasks.statusDownloadingNoTotalPct', { pct, speed, done })
        return t('tasks.statusDownloadingPct', {
          pct,
          speed,
          eta: formatRemaining(eta === null ? null : Math.max(0, eta)),
          done,
          total: task.totalBytesIsEstimate ? formatApproxBytes(totalBytes) : formatBytes(totalBytes),
        })
      }
    }
    case 'queued':
      return queuePosition > 0 ? t('tasks.statusQueuedPos', { pos: queuePosition }) : t('tasks.statusQueued')
    case 'extracting':
      return t('tasks.statusExtracting')
    case 'postprocessing':
      return task.activePostProcessKind
        ? t(`enum.TaskPostProcessKind.${task.activePostProcessKind}`)
        : t('tasks.statusPostprocessing')
    case 'paused':
      return t('tasks.statusPaused', { pct: formatPercent(task.progressRatio) })
    case 'interrupted':
      return t('tasks.statusInterrupted')
    case 'cancelled':
      return t('tasks.statusCancelled')
    case 'completed': {
      if (isTaskFileMissing(task)) return t('tasks.statusMissing')
      const ext = taskExtensionLabel(task)
      const sizeBytes = taskPrimaryArtifact(task)?.sizeBytes ?? task.totalBytes
      const when = formatWhen(task.completedAtMs ?? task.updatedAtMs)
      if (ext && sizeBytes && sizeBytes > 0) {
        return t('tasks.statusCompleted', { ext, size: formatBytes(sizeBytes), when })
      }
      return t('tasks.statusCompletedSimple', { when })
    }
    case 'attention_needed': {
      const prob = presentDiagnosis(task.diagnosisJson, task.statusDetailCode)
      return t('tasks.statusAttention', { summary: prob?.what ?? t('enum.TaskStatusKind.attention_needed') })
    }
    case 'failed': {
      const prob = presentDiagnosis(task.diagnosisJson, task.statusDetailCode)
      return t('tasks.statusFailed', { summary: prob?.what ?? t('enum.TaskStatusKind.failed') })
    }
  }
}

/** Put aside because YouTube holds back a better picture; the user may take the available one. */
export function isShelvedForQuality(task: TaskRecord): boolean {
  return task.status === 'attention_needed' && task.statusDetailCode === 'quality_restricted'
}

/** Made when a part of a video could be downloaded; the backend (OldClipTask.cs) decides that it must not run again. */
export function isOldClipTask(task: TaskRecord): boolean {
  try {
    const intent = JSON.parse(task.effectiveIntentJson) as { clipSection?: { state?: string } | null } | null
    return intent?.clipSection?.state === 'explicit'
  } catch {
    return false
  }
}

export function presentStatusDetail(code: string | null | undefined): string | null {
  if (!code) return null
  return td(`taskDetail.${code}`) ?? null
}

/** What did not work in a finished download, such as a cover that could not be added. */
export function presentCompletionWarning(task: TaskRecord): string | null {
  const prefix = `${DEGRADED_STATUS_DETAIL_PREFIX}:`
  if (task.status !== 'completed' || !task.statusDetailCode?.startsWith(prefix)) return null
  return presentPostProcessWarning(task.statusDetailCode.slice(prefix.length))
}
