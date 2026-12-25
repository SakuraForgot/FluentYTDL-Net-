import type {
  ArtifactManifestEntry,
  DeliveryMode,
  DynamicRangeKind,
  TaskRecord,
  VideoCodecFamily,
} from '../contracts/generated'
import { t, td } from '../i18n'
import type { QualityBadgeSpec } from './badges'

export type ProgressState = 'determinate' | 'indeterminate' | 'paused' | 'error'
import { dynamicRangeBadge, tierBadge, videoCodecBadge } from './badges'
import { presentDiagnosis } from './diagnostics'
import { formatBytes, formatPercent, formatRemaining, formatSpeed, formatWhen } from './format'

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

const TELEMETRY_HOLD_MS = 8000
const MAX_TELEMETRY_HOLD_ENTRIES = 2000

interface TelemetryHoldEntry {
  streamKey: string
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
      const now = Date.now()
      const streamKey = `${task.activeStreamKind ?? ''}:${task.activeStreamIndex ?? ''}`
      const prev = telemetryHoldCache.get(task.id)
      const sameStream = prev?.streamKey === streamKey

      let speedBps: number | null =
        task.speedBytesPerSec !== null && task.speedBytesPerSec !== undefined && task.speedBytesPerSec > 0
          ? task.speedBytesPerSec
          : null
      const speedAt =
        speedBps !== null
          ? now
          : prev && now - prev.speedAt <= TELEMETRY_HOLD_MS
            ? prev.speedAt
            : 0
      if (speedBps === null && prev?.speedBps !== null && prev?.speedBps !== undefined && now - prev.speedAt <= TELEMETRY_HOLD_MS) {
        speedBps = prev.speedBps
      }

      const totalBytes: number | null =
        task.totalBytes !== null && task.totalBytes !== undefined && task.totalBytes > 0
          ? task.totalBytes
          : sameStream
            ? (prev?.totalBytes ?? null)
            : null

      let doneBytes: number | null =
        task.downloadedBytes !== null && task.downloadedBytes !== undefined && task.downloadedBytes >= 0
          ? task.downloadedBytes
          : sameStream
            ? (prev?.doneBytes ?? null)
            : null
      if (sameStream && doneBytes !== null && prev?.doneBytes !== null && prev?.doneBytes !== undefined) {
        doneBytes = Math.max(doneBytes, prev.doneBytes)
      }

      let etaSec: number | null =
        task.etaSeconds !== null &&
        task.etaSeconds !== undefined &&
        task.etaSeconds >= 0 &&
        (task.etaSeconds > 0 || task.progressRatio >= 0.995)
          ? task.etaSeconds
          : null
      let etaAt = etaSec !== null ? now : sameStream ? (prev?.etaAt ?? 0) : 0

      if (etaSec === null && speedBps !== null && speedBps > 0 && totalBytes !== null && doneBytes !== null && totalBytes > doneBytes) {
        etaSec = Math.max(0, Math.round((totalBytes - doneBytes) / speedBps))
        etaAt = now
      } else if (etaSec === null && sameStream && prev?.etaSec !== null && prev?.etaSec !== undefined && now - prev.etaAt <= TELEMETRY_HOLD_MS) {
        etaSec = Math.max(0, prev.etaSec - Math.floor((now - prev.etaAt) / 1000))
      }

      if (telemetryHoldCache.size >= MAX_TELEMETRY_HOLD_ENTRIES && !telemetryHoldCache.has(task.id)) {
        telemetryHoldCache.clear()
      }
      telemetryHoldCache.set(task.id, {
        streamKey,
        speedBps: speedBps !== null ? speedBps : null,
        speedAt,
        etaSec,
        etaAt,
        doneBytes,
        totalBytes,
      })

      const pct = formatPercent(task.progressRatio)
      const done = formatBytes(doneBytes ?? (totalBytes ? totalBytes * task.progressRatio : 0))
      const speed = formatSpeed(speedBps)
      if (totalBytes && totalBytes > 0) {
        return t('tasks.statusDownloadingPct', {
          pct,
          speed,
          eta: formatRemaining(etaSec),
          done,
          total: formatBytes(totalBytes),
        })
      }
      return t('tasks.statusDownloadingNoTotalPct', { pct, speed, done })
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

export function presentStatusDetail(code: string | null | undefined): string | null {
  if (!code) return null
  const base = code.startsWith('degraded:') ? 'degraded' : code
  return td(`taskDetail.${base}`) ?? null
}
