import {
  TOOLCHAIN_PROGRESS_PUSH_TOPIC,
  type AccountAuthStatus,
  type AppBootstrapSnapshot,
  type ApplyOnlineYtDlpUpdateRequest,
  type AppSettings,
  type AuthOperationResponse,
  type BatchParseResult,
  type CheckToolUpdateRequest,
  type CustomArgsValidationResult,
  type EnqueueBatchItem,
  type EnqueueBatchRequest,
  type EnqueueBatchResponse,
  type EnqueueSingleRequest,
  type ExecutionPlan,
  type ExpandForDownloadRequest,
  type ExpandForDownloadResponse,
  type ExportBugBundleRequest,
  type ExportMediaReportRequest,
  type ExportPathResponse,
  type ExtractSingleRequest,
  type ExtractSingleResponse,
  type ExternalToolKind,
  type GatekeeperStatusDto,
  type ImportCookieTextRequest,
  type ImportLegacyDataRequest,
  type ImportLocalToolRequest,
  type InspectMediaFileRequest,
  type LegacyImportResult,
  type MediaInspectionReport,
  type MediaSummary,
  type NotificationRecord,
  type OpenInteractiveAuthRequest,
  type DeleteAccountProfileRequest,
  type RenameAccountProfileRequest,
  type RenewAccountProfileRequest,
  type ParsedUrlTarget,
  type ParseInputRequest,
  type PickFileSystemRequest,
  type PickFileSystemResponse,
  type DroppedFileResponse,
  type FindKnownVideosRequest,
  type FindKnownVideosResponse,
  type PlaylistStreamBatchPayload,
  type PlaylistStreamSummary,
  type PotDiagnosticStatus,
  type ProbeThumbnailsRequest,
  type ProbeThumbnailsResponse,
  type VideoPreviewRequest,
  type VideoPreviewResponse,
  type QueryTasksRequest,
  type ResolvePlanRequest,
  type ResolvePlanResponse,
  type StartPlaylistStreamRequest,
  type SwitchAccountProfileRequest,
  type TaskControlRequest,
  type TaskControlResponse,
  type TaskPageResult,
  type TaskRecord,
  type ToggleSabrFlagRequest,
  type ToolDownloadProgressPayload,
  type ToolReleaseCheckResult,
  type ToolStatusRecord,
  type TraceLogEntry,
  type ChangeDownloadPresetRequest,
  type DeleteNotificationsRequest,
  type SettingsBackupRequest,
  type UpdateSettingsRequest,
  type UpdateSettingsResponse,
  type ValidateCustomArgsRequest,
} from '../../contracts/generated'
import { HostRpcError } from '../hostBridge'
import {
  AURORA,
  authStatus,
  defaultSettings,
  EP_TITLES,
  initialLogs,
  initialNotifications,
  initialTasks,
  mediaForSummary,
  MOCK_DOWNLOAD_DIR,
  POT,
  summary,
  mockAccount,
  mockStreams,
  TOOLS,
} from './mockData'
import { changePresets, syncPresets } from './mockPresets'
import { cascade, resolvePlan } from './mockPlanner'

type PushCallback = (topic: string, data: unknown) => void

let pushCb: PushCallback | null = null
let stateSettings: AppSettings = defaultSettings()
stateSettings = { ...stateSettings, presets: [{ id: 'preset-1', name: '', config: stateSettings.defaultPreset }], activePresetId: 'preset-1' }
let stateYtAuth: AccountAuthStatus = authStatus('youtube')
let stateXAuth: AccountAuthStatus = authStatus('x')
let stateGatekeeper: GatekeeperStatusDto = { pausedByRateLimit: false, reasonCode: null, trippedAtUtc: null }
let stateTools: ToolStatusRecord[] = TOOLS.map((t) => ({ ...t }))
let statePot: PotDiagnosticStatus = { ...POT, probeSteps: POT.probeSteps.map((s) => ({ ...s })) }
let stateTasks: TaskRecord[] = initialTasks()
let stateNotifs: NotificationRecord[] = initialNotifications()
const stateLogs: TraceLogEntry[] = initialLogs()
let tickerStarted = false
const cancelledRequests = new Set<string>()
const mediaCache = new Map<string, ReturnType<typeof mediaForSummary>>()
let uid = 200

export function registerMockPushSink(cb: PushCallback): void {
  pushCb = cb
}

export function cancelMockRequest(requestId: string): void {
  cancelledRequests.add(requestId)
}

function push(topic: string, data: unknown): void {
  pushCb?.(topic, data)
}

function addLog(level: TraceLogEntry['level'], category: string, message: string): void {
  const entry: TraceLogEntry = {
    seq: stateLogs.length + 1,
    timestampUtc: new Date().toISOString(),
    level,
    sessionId: 'mock',
    flowId: null,
    taskId: null,
    runId: null,
    attemptId: null,
    category,
    message,
  }
  stateLogs.push(entry)
  push('logs.batch', [entry])
}

function addNotif(severity: string, messageCode: string, parameters: Record<string, string>): void {
  stateNotifs = [
    {
      id: ++uid,
      severity,
      messageCode,
      parameters,
      isRead: false,
      createdAtUtc: new Date().toISOString(),
    },
    ...stateNotifs,
  ]
  push('notifications.updated', stateNotifs)
}

function startTicker(): void {
  if (tickerStarted || typeof window === 'undefined') return
  tickerStarted = true
  window.setInterval(() => {
    const running = stateTasks.filter((t) => t.status === 'downloading' || t.status === 'postprocessing').length
    let slots = Math.max(0, stateSettings.maxConcurrentDownloads - running)
    if (!stateGatekeeper.pausedByRateLimit && slots > 0) {
      for (const task of [...stateTasks].reverse()) {
        if (task.status === 'queued' && slots > 0) {
          slots -= 1
          const next: TaskRecord = {
            ...task,
            status: 'downloading',
            activeStreamKind: 'video',
            activeStreamIndex: null,
            activeStreamTotal: null,
            activePostProcessKind: null,
            speedBytesPerSec: 2.8e6 + Math.random() * 1.4e6,
            totalBytes: task.totalBytes ?? 3.8e8,
            downloadedBytes: task.downloadedBytes ?? 0,
            updatedAtMs: Date.now(),
          }
          replaceTask(next)
          push('task.updated', next)
        }
      }
    }

    for (const task of stateTasks) {
      if (task.status !== 'downloading') continue
      const total = task.totalBytes ?? 3.8e8
      const speed = Math.max(1.2e6, (task.speedBytesPerSec ?? 3e6) + (Math.random() - 0.5) * 6e5)
      const ratio = Math.min(0.96, task.progressRatio + (speed * 0.5) / total)
      const downloaded = Math.round(total * ratio)
      const eta = ratio < 0.96 ? Math.max(1, Math.round((total - downloaded) / speed)) : 0
      if (ratio >= 0.96) {
        const merging: TaskRecord = {
          ...task,
          status: 'postprocessing',
          progressRatio: 0.98,
          activeStreamKind: null,
          activeStreamIndex: null,
          activeStreamTotal: null,
          activePostProcessKind: 'merging',
          speedBytesPerSec: null,
          etaSeconds: 0,
          downloadedBytes: total,
          updatedAtMs: Date.now(),
        }
        replaceTask(merging)
        push('task.updated', merging)
        const showStep = (kind: TaskRecord['activePostProcessKind'], delay: number) =>
          window.setTimeout(() => {
            const next: TaskRecord = { ...merging, activePostProcessKind: kind, updatedAtMs: Date.now() }
            replaceTask(next)
            push('task.updated', next)
          }, delay)
        showStep('embedding_thumbnail', 1500)
        showStep('moving_files', 3000)
        window.setTimeout(() => {
          const done: TaskRecord = {
            ...merging,
            streams: null,
            status: 'completed',
            progressRatio: 1,
            activeStreamKind: null,
            activeStreamIndex: null,
            activeStreamTotal: null,
            activePostProcessKind: null,
            completedAtMs: Date.now(),
            updatedAtMs: Date.now(),
            artifacts: [
              {
                id: ++uid,
                taskId: merging.id,
                kind: 'primary_media',
                fullPath: `${stateSettings.defaultPreset.outputDirectory}\\${merging.title}.mkv`,
                sizeBytes: total,
                volumeSerial: null,
                fileIndexHigh: null,
                fileIndexLow: null,
                existsOnDisk: true,
                recordedAtUtc: new Date().toISOString(),
              },
            ],
          }
          replaceTask(done)
          push('task.updated', done)
          addNotif('info', 'task_completed', { title: done.title, taskId: done.id, detail: '' })
          addLog('info', 'download', `Task ${done.id} completed: ${done.title}`)
        }, 4000)
      } else {
        const updated: TaskRecord = {
          ...task,
          activeStreamKind: 'video',
          streams: mockStreams(total, ratio),
          progressRatio: ratio,
          speedBytesPerSec: speed,
          etaSeconds: eta,
          downloadedBytes: downloaded,
          updatedAtMs: Date.now(),
        }
        replaceTask(updated)
        push('task.updated', updated)
      }
    }
  }, 500)
}

function replaceTask(next: TaskRecord): void {
  const idx = stateTasks.findIndex((t) => t.id === next.id)
  if (idx >= 0) {
    stateTasks = stateTasks.map((t, i) => (i === idx ? next : t))
  } else {
    stateTasks = [next, ...stateTasks]
  }
}

function parseSingleUrl(raw: string): ParsedUrlTarget {
  const trimmed = raw.trim()
  const base = (partial: Partial<ParsedUrlTarget>): ParsedUrlTarget => ({
    originalInput: trimmed,
    normalizedUrl: trimmed,
    platform: 'youtube',
    targetKind: 'yt_video',
    accepted: true,
    rejectionCode: null,
    videoId: null,
    listId: null,
    listKind: 'none',
    channelIdentifier: null,
    channelTab: null,
    searchQuery: null,
    startTimestampSeconds: null,
    isShortsPath: false,
    isLivePath: false,
    needsRemoteProbe: false,
    cookiePlatform: 'youtube',
    suggestedDefaultScope: 'single_video',
    ...partial,
  })

  if (!trimmed) return base({ platform: 'unknown', targetKind: 'invalid', accepted: false, rejectionCode: 'empty_input', cookiePlatform: null })
  if (/\s/.test(trimmed)) return base({ platform: 'unknown', targetKind: 'invalid', accepted: false, rejectionCode: 'contains_whitespace', cookiePlatform: null })

  if (trimmed.startsWith('ytsearch:')) {
    const q = trimmed.slice('ytsearch:'.length).trim()
    if (!q) return base({ targetKind: 'invalid', accepted: false, rejectionCode: 'empty_search_query' })
    return base({ targetKind: 'yt_search', searchQuery: q, suggestedDefaultScope: 'playlist' })
  }

  let u: URL
  try {
    u = new URL(trimmed)
  } catch {
    return base({ platform: 'unknown', targetKind: 'invalid', accepted: false, rejectionCode: 'invalid_url', cookiePlatform: null })
  }

  const host = u.hostname.toLowerCase()
  const path = u.pathname

  if (host === 'x.com' || host.endsWith('.x.com') || host === 'twitter.com' || host.endsWith('.twitter.com')) {
    if (/\/status\/\d+/.test(path)) {
      return base({ platform: 'twitter', targetKind: 'x_status', cookiePlatform: 'twitter', videoId: path.split('/').pop() ?? null })
    }
    if (path.includes('/bookmarks')) return base({ platform: 'twitter', targetKind: 'unsupported', accepted: false, rejectionCode: 'x_bookmarks_unsupported', cookiePlatform: 'twitter' })
    return base({ platform: 'twitter', targetKind: 'unsupported', accepted: false, rejectionCode: 'x_non_content_page', cookiePlatform: 'twitter' })
  }

  if (host === 'youtu.be') {
    const vid = path.replace(/^\/+/, '').split('/')[0]
    const listId = u.searchParams.get('list')
    if (!vid) return base({ targetKind: 'invalid', accepted: false, rejectionCode: 'yt_missing_video_id' })
    if (listId) return base({ targetKind: 'yt_video_in_playlist', videoId: vid, listId, listKind: 'standard' })
    return base({ targetKind: 'yt_video', videoId: vid })
  }

  if (host === 'youtube.com' || host.endsWith('.youtube.com')) {
    if (/\/(community|about|posts)(\/|$)/i.test(path)) {
      return base({ targetKind: 'unsupported', accepted: false, rejectionCode: 'yt_channel_tab_no_media' })
    }
    const vParam = u.searchParams.get('v')
    const listParam = u.searchParams.get('list')
    if (path === '/watch') {
      const isMix = listParam?.toUpperCase().startsWith('RD')
      const listKind = isMix ? 'mix_radio' : 'standard'
      if (vParam) {
        if (listParam) return base({ targetKind: 'yt_video_in_playlist', videoId: vParam, listId: listParam, listKind })
        return base({ targetKind: 'yt_video', videoId: vParam })
      }
      if (listParam) return base({ targetKind: 'yt_playlist', listId: listParam, listKind, suggestedDefaultScope: 'playlist' })
      return base({ targetKind: 'invalid', accepted: false, rejectionCode: 'yt_missing_video_id' })
    }
    if (path === '/playlist') {
      if (!listParam) return base({ targetKind: 'invalid', accepted: false, rejectionCode: 'yt_missing_list_id' })
      const isMix = listParam.toUpperCase().startsWith('RD')
      return base({ targetKind: 'yt_playlist', listId: listParam, listKind: isMix ? 'mix_radio' : 'standard', suggestedDefaultScope: 'playlist' })
    }
    if (path.startsWith('/shorts/')) {
      return base({ targetKind: 'yt_video', videoId: path.split('/')[2] ?? 'short', isShortsPath: true })
    }
    if (path.startsWith('/@') || path.startsWith('/channel/') || path.startsWith('/c/') || path.startsWith('/user/')) {
      const tab: ParsedUrlTarget['channelTab'] = path.endsWith('/shorts') ? 'shorts' : path.endsWith('/streams') ? 'streams' : 'videos'
      return base({ targetKind: 'yt_channel', channelIdentifier: path.split('/')[1] ?? '@channel', channelTab: tab, suggestedDefaultScope: 'playlist' })
    }
    return base({ targetKind: 'unsupported', accepted: false, rejectionCode: 'yt_unrecognized_path' })
  }

  return base({ platform: 'unknown', targetKind: 'unsupported', accepted: false, rejectionCode: 'unsupported_platform', cookiePlatform: null })
}

function makeTaskFromMedia(
  target: ParsedUrlTarget,
  media: typeof AURORA | null,
  plan: ExecutionPlan,
  intent: ReturnType<typeof cascade>,
  summary?: MediaSummary | null,
): TaskRecord {
  const id = `${(target.videoId ?? 'vid').slice(0, 6)}${(++uid).toString(36)}`
  const now = Date.now()
  return {
    id,
    url: target.normalizedUrl,
    normalizedUrl: target.normalizedUrl,
    platform: target.platform,
    videoId: target.videoId,
    title: media?.summary.title ?? summary?.title ?? target.originalInput,
    channelName: media?.summary.channelName ?? summary?.channelName ?? 'Arctic Frames',
    durationSeconds: media?.summary.durationSeconds ?? summary?.durationSeconds ?? 420,
    status: 'queued',
    statusDetailCode: null,
    progressRatio: 0,
    speedBytesPerSec: null,
    etaSeconds: null,
    downloadedBytes: null,
    totalBytes: media ? (media.videoStreams[0]?.sizeBytes ?? 3.5e8) : 3.5e8,
    effectiveIntentJson: JSON.stringify(intent),
    executionPlanJson: JSON.stringify(plan),
    diagnosisJson: null,
    failureLogPath: null,
    createdAtMs: now,
    updatedAtMs: now,
    completedAtMs: null,
    artifacts: [],
    thumbnailUrl: media?.summary.previewThumbnailUrl ?? summary?.previewThumbnailUrl ?? (target.videoId ? `https://i.ytimg.com/vi/${encodeURIComponent(target.videoId)}/mqdefault.jpg` : null),
    activeStreamKind: null,
    activeStreamIndex: null,
    activeStreamTotal: null,
    activePostProcessKind: null,
    streams: null,
    totalBytesIsEstimate: false,
  }
}

export function triggerMockRateLimit(): void {
  stateGatekeeper = { pausedByRateLimit: true, reasonCode: 'rate_limited_429', trippedAtUtc: new Date().toISOString() }
  push('gatekeeper.changed', stateGatekeeper)
  addLog('warning', 'gatekeeper', 'Simulated HTTP 429 rate-limit triggered')
}

export function openMockFirstRunWizard(): void {
  stateSettings = { ...stateSettings, welcomeGuideShownForVersion: '' }
  push('settings.updated', stateSettings)
}

function wait(ms: number): Promise<void> {
  return new Promise((r) => window.setTimeout(r, ms))
}

export async function invokeMockCommand<TRes = unknown>(command: string, payload: unknown, requestId: string): Promise<TRes> {
  startTicker()
  switch (command) {
    case 'app.bootstrap': {
      const search = typeof window !== 'undefined' ? new URLSearchParams(window.location.search) : null
      if (search?.get('firstRun') === '1') {
        stateSettings = { ...stateSettings, welcomeGuideShownForVersion: '' }
      }
      const prefersDark = typeof window !== 'undefined' && window.matchMedia?.('(prefers-color-scheme: dark)').matches
      const snap: AppBootstrapSnapshot = {
        appVersion: '4.0.0',
        appRoot: 'C:\\FluentYTDL',
        dataRoot: 'C:\\FluentYTDL\\data',
        defaultDownloadDir: MOCK_DOWNLOAD_DIR,
        effectiveLanguage: stateSettings.language === 'auto' ? 'zh-CN' : stateSettings.language,
        isWindowMaximized: false,
        windowRoute: 'main',
        settings: stateSettings,
        customArgsValidation: { discoveryAcceptedTokens: [], discoveryWarnings: [], downloadAcceptedTokens: [], downloadWarnings: [], redactedDiscoveryPreview: '', redactedDownloadPreview: '' },
        youtubeAuth: stateYtAuth,
        xAuth: stateXAuth,
        gatekeeper: stateGatekeeper,
        tools: stateTools,
        potStatus: statePot,
        initialTasks: { items: stateTasks, hasMore: false, nextCursorUpdatedAtMs: null, nextCursorId: null },
        notifications: stateNotifs,
        recentLogs: stateLogs,
        desktopShortcutExists: stateSettings.desktopShortcutEnabled,
        startMenuShortcutExists: stateSettings.startMenuShortcutEnabled,
        toolsInUserPath: stateSettings.addToolsToUserPath,
        systemAccentColor: null,
        systemPrefersDark: Boolean(prefersDark),
      }
      return snap as TRes
    }

    case 'url.parse': {
      const req = payload as ParseInputRequest
      const lines = req.rawInput.split(/\r?\n/).map((s) => s.trim()).filter(Boolean)
      const res: BatchParseResult = { targets: lines.map(parseSingleUrl) }
      return res as TRes
    }

    case 'extract.single': {
      const req = payload as ExtractSingleRequest
      await wait(360)
      const target = parseSingleUrl(req.url)
      const vid = target.videoId ?? 'Qx7pLm2Lf0A'
      const cached = mediaCache.get(vid)
      const isGuest = stateSettings.temporaryAnonymousMode || !(stateYtAuth.hasSavedCookie && stateYtAuth.hasValidAuthMarker)
      const baseMedia = vid === AURORA.summary.mediaId || !cached
        ? (vid === AURORA.summary.mediaId ? AURORA : mediaForSummary(summary(vid, AURORA.summary.title, 768, null)))
        : cached
      const media = {
        ...baseMedia,
        sabrRestrictedSuspected: stateSettings.temporaryAnonymousMode,
        resolvedAsGuest: isGuest,
        accountScopeKey: isGuest ? 'anon' : (stateYtAuth.activeProfileId ?? 'main'),
      }
      const intent = cascade(stateSettings.defaultPreset, [req.presetOverride, req.itemOverride])
      const plan = resolvePlan(media, intent)
      const res: ExtractSingleResponse = { target, media, intent, plan }
      return res as TRes
    }

    case 'extract.preview': {
      const target = parseSingleUrl((payload as VideoPreviewRequest).url)
      await wait(120)
      const known = target.videoId === AURORA.summary.mediaId ? AURORA.summary : null
      return {
        title: known?.title ?? null,
        channelName: known?.channelName ?? null,
        thumbnailUrl: known?.previewThumbnailUrl ?? null,
      } satisfies VideoPreviewResponse as TRes
    }

    case 'extract.playlist_stream': {
      const req = payload as StartPlaylistStreamRequest
      const parsed = parseSingleUrl(req.url)
      const isChannel = parsed.targetKind === 'yt_channel' || parsed.targetKind === 'yt_custom_path'
      const tab = parsed.channelTab ?? 'videos'
      if (isChannel && tab === 'streams') {
        await wait(120)
        push('playlist.batch', {
          streamId: req.streamId,
          items: [],
          isComplete: true,
          totalSoFar: 0,
          errorCode: null,
          errorMessage: null,
          playlistTitle: null,
          playlistUploader: null,
          routeFailures: null,
        } satisfies PlaylistStreamBatchPayload)
        return { streamId: req.streamId, totalItems: 0, cancelled: false } satisfies PlaylistStreamSummary as TRes
      }
      const offset = tab === 'shorts' ? 7 : tab === 'streams' ? 13 : 0
      const total = isChannel && tab === 'shorts' ? 8 : 24
      const mockTitle = isChannel
        ? (tab === 'shorts' ? 'Arctic Frames - Shorts' : 'Arctic Frames - Videos')
        : (parsed.listKind === 'mix_radio' ? 'Mix - Aurora over Lofoten' : 'Lofoten 4K Collection')
      const mockUploader = isChannel
        ? 'Arctic Frames'
        : (parsed.listKind === 'mix_radio' ? 'YouTube' : 'Arctic Frames')
      let sent = 0
      while (sent < total) {
        if (cancelledRequests.has(requestId)) {
          cancelledRequests.delete(requestId)
          push('playlist.batch', { streamId: req.streamId, items: [], isComplete: true, totalSoFar: sent, errorCode: 'cancelled', errorMessage: null, playlistTitle: null, playlistUploader: null, routeFailures: null } satisfies PlaylistStreamBatchPayload)
          return { streamId: req.streamId, totalItems: sent, cancelled: true } satisfies PlaylistStreamSummary as TRes
        }
        await wait(140)
        const batch: MediaSummary[] = []
        const count = Math.min(4, total - sent)
        for (let i = 0; i < count; i++) {
          sent += 1
          const prefix = tab === 'shorts' ? '#Shorts ' : tab === 'streams' ? 'LIVE · ' : ''
          const title = prefix + EP_TITLES[(sent - 1 + offset) % EP_TITLES.length]
          const dur = tab === 'shorts' ? 30 + sent * 3 : 240 + ((sent * 137) % 900)
          const item = summary(`${tab}_${sent}`, title, dur, sent)
          mediaCache.set(item.mediaId, mediaForSummary(item))
          batch.push(item)
        }
        push('playlist.batch', {
          streamId: req.streamId,
          items: batch,
          isComplete: sent >= total,
          totalSoFar: sent,
          errorCode: null,
          errorMessage: null,
          playlistTitle: mockTitle,
          playlistUploader: mockUploader,
          routeFailures: null,
        } satisfies PlaylistStreamBatchPayload)
      }
      return { streamId: req.streamId, totalItems: sent, cancelled: false } satisfies PlaylistStreamSummary as TRes
    }

    case 'tasks.find_known': {
      const req = payload as FindKnownVideosRequest
      return { urls: req.urls.filter((_, i) => i % 4 === 1), deselect: stateSettings.skipKnownVideos } satisfies FindKnownVideosResponse as TRes
    }

    case 'extract.expand_for_download': {
      const req = payload as ExpandForDownloadRequest
      const { policy, autoThreshold, hardMaxItems } = stateSettings.defaultPreset.blindPlaylistExpand
      const isList = (x: ParsedUrlTarget) => ['yt_playlist', 'yt_channel', 'yt_custom_path', 'yt_search'].includes(x.targetKind)
      const wantsToPick = req.forPicking || policy === 'always_inspect_list'
      if (wantsToPick && !req.forPicking && req.targets.length === 1 && isList(req.targets[0])) {
        return { decision: 'pick', items: [], truncated: false, maxItems: hardMaxItems, skippedCount: 0 } satisfies ExpandForDownloadResponse as TRes
      }
      await wait(900)
      let listCount = 0
      const items = req.targets.flatMap((target): EnqueueBatchItem[] => {
        if (!isList(target)) return [{ target, media: null, itemOverride: null, summary: null }]
        return Array.from({ length: target.targetKind === 'yt_playlist' ? 24 : 230 }, (_, i) => {
          listCount += 1
          const item = summary(`exp_${listCount}`, EP_TITLES[i % EP_TITLES.length], 240 + ((i * 137) % 900), i + 1)
          return { target: parseSingleUrl(item.canonicalUrl), media: null, itemOverride: null, summary: item }
        })
      })
      const decision = wantsToPick && listCount > 0
        ? 'pick'
        : policy === 'auto_within_threshold' && listCount > autoThreshold ? 'confirm' : 'enqueue'
      return { decision, items, truncated: false, maxItems: hardMaxItems, skippedCount: listCount > 0 ? 3 : 0 } satisfies ExpandForDownloadResponse as TRes
    }

    case 'cover.probe': {
      const req = payload as ProbeThumbnailsRequest
      await wait(180)
      const candidates = req.candidates.map((c) => {
        if (c.probeState !== 'unprobed') return c
        if (c.width === 120 && c.height === 90) {
          return { ...c, probeState: 'placeholder_too_small' as const, contentLengthBytes: 2410 }
        }
        const px = (c.width ?? 640) * (c.height ?? 360)
        const bytes = px >= 1280 * 720 ? 248320 : px >= 640 * 480 ? 74200 : 41800
        return { ...c, probeState: 'available' as const, contentLengthBytes: bytes }
      })
      return { candidates } satisfies ProbeThumbnailsResponse as TRes
    }

    case 'plan.resolve': {
      const req = payload as ResolvePlanRequest
      const intent = cascade(req.baseConfig ?? stateSettings.defaultPreset, [req.presetOverride, req.batchOverride, req.itemOverride])
      const plan = resolvePlan(req.media, intent)
      const res: ResolvePlanResponse = { intent, plan }
      return res as TRes
    }

    case 'tasks.enqueue_single': {
      const req = payload as EnqueueSingleRequest
      const intent = cascade(stateSettings.defaultPreset, [req.presetOverride, req.batchOverride, req.itemOverride])
      const plan = resolvePlan(req.media, intent)
      const created = makeTaskFromMedia(req.target, req.media, plan, intent)
      stateTasks = [created, ...stateTasks]
      push('task.updated', created)
      return created as TRes
    }

    case 'tasks.enqueue_batch': {
      const req = payload as EnqueueBatchRequest
      const created: TaskRecord[] = []
      for (const item of req.items) {
        const intent = cascade(stateSettings.defaultPreset, [req.batchOverride, item.itemOverride])
        const plan = resolvePlan(item.media, intent)
        const rec = makeTaskFromMedia(item.target, item.media, plan, intent, item.summary)
        created.push(rec)
      }
      stateTasks = [...created.reverse(), ...stateTasks]
      push('tasks.reloaded', { items: stateTasks, hasMore: false, nextCursorUpdatedAtMs: null, nextCursorId: null } satisfies TaskPageResult)
      return { tasks: created } satisfies EnqueueBatchResponse as TRes
    }

    case 'tasks.query': {
      const req = (payload as QueryTasksRequest | undefined) ?? { statusFilter: null, searchQuery: null, limit: 150 }
      let items = stateTasks
      if (req.statusFilter) items = items.filter((t) => t.status === req.statusFilter)
      return { items: items.slice(0, req.limit), hasMore: false, nextCursorUpdatedAtMs: null, nextCursorId: null } satisfies TaskPageResult as TRes
    }

    case 'tasks.control': {
      const req = payload as TaskControlRequest
      const task = stateTasks.find((t) => t.id === req.taskId)
      if (!task) return { accepted: false, updatedTask: null, deletedFiles: 0, errorMessage: null } satisfies TaskControlResponse as TRes
      if (req.action === 'pause') {
        const next: TaskRecord = {
          ...task,
          status: 'paused',
          statusDetailCode: 'paused_by_user',
          speedBytesPerSec: null,
          etaSeconds: null,
          activeStreamKind: null,
          activeStreamIndex: null,
          activeStreamTotal: null,
          activePostProcessKind: null,
          updatedAtMs: Date.now(),
        }
        replaceTask(next)
        push('task.updated', next)
        return { accepted: true, updatedTask: next, deletedFiles: 0, errorMessage: null } satisfies TaskControlResponse as TRes
      }
      if (req.action === 'resume' || req.action === 'retry' || req.action === 'accept_quality') {
        const next: TaskRecord = {
          ...task,
          status: 'queued',
          progressRatio: req.action === 'retry' ? 0 : task.progressRatio,
          downloadedBytes: req.action === 'retry' ? null : task.downloadedBytes,
          totalBytes: req.action === 'retry' ? null : task.totalBytes,
          speedBytesPerSec: null,
          etaSeconds: null,
          diagnosisJson: null,
          statusDetailCode: null,
          updatedAtMs: Date.now(),
        }
        replaceTask(next)
        push('task.updated', next)
        return { accepted: true, updatedTask: next, deletedFiles: 0, errorMessage: null } satisfies TaskControlResponse as TRes
      }
      if (req.action === 'cancel') {
        const next: TaskRecord = {
          ...task,
          status: 'cancelled',
          statusDetailCode: 'cancelled_by_user',
          speedBytesPerSec: null,
          etaSeconds: null,
          activeStreamKind: null,
          activeStreamIndex: null,
          activeStreamTotal: null,
          activePostProcessKind: null,
          updatedAtMs: Date.now(),
        }
        replaceTask(next)
        push('task.updated', next)
        return { accepted: true, updatedTask: next, deletedFiles: 0, errorMessage: null } satisfies TaskControlResponse as TRes
      }
      if (req.action === 'remove') {
        stateTasks = stateTasks.filter((t) => t.id !== req.taskId)
        push('tasks.reloaded', { items: stateTasks, hasMore: false, nextCursorUpdatedAtMs: null, nextCursorId: null })
        return { accepted: true, updatedTask: null, deletedFiles: req.deleteFiles ? 1 : 0, errorMessage: null } satisfies TaskControlResponse as TRes
      }
      return { accepted: true, updatedTask: task, deletedFiles: 0, errorMessage: null } satisfies TaskControlResponse as TRes
    }

    case 'settings.backup':
      return { outputPath: (payload as SettingsBackupRequest).path } as TRes

    case 'settings.change_preset':
    case 'settings.restore':
    case 'settings.update': {
      const req: UpdateSettingsRequest =
        command === 'settings.update'
          ? (payload as UpdateSettingsRequest)
          : {
              settings:
                command === 'settings.restore' ? stateSettings : changePresets(stateSettings, payload as ChangeDownloadPresetRequest),
              desktopShortcutEnabled: null,
              startMenuShortcutEnabled: null,
              toolsInUserPath: null,
            }
      stateSettings = syncPresets({
        ...req.settings,
        desktopShortcutEnabled: req.desktopShortcutEnabled ?? req.settings.desktopShortcutEnabled,
        startMenuShortcutEnabled: req.startMenuShortcutEnabled ?? req.settings.startMenuShortcutEnabled,
        addToolsToUserPath: req.toolsInUserPath ?? req.settings.addToolsToUserPath,
      })
      push('settings.updated', stateSettings)
      const res: UpdateSettingsResponse = {
        settings: stateSettings,
        customArgsValidation: {
          discoveryAcceptedTokens: stateSettings.customDiscoveryArgs.split(/\s+/).filter(Boolean),
          discoveryWarnings: [],
          downloadAcceptedTokens: stateSettings.customDownloadArgs.split(/\s+/).filter(Boolean),
          downloadWarnings: [],
          redactedDiscoveryPreview: stateSettings.customDiscoveryArgs,
          redactedDownloadPreview: stateSettings.customDownloadArgs,
        },
        desktopShortcutExists: stateSettings.desktopShortcutEnabled,
        startMenuShortcutExists: stateSettings.startMenuShortcutEnabled,
        toolsInUserPath: stateSettings.addToolsToUserPath,
      }
      return res as TRes
    }

    case 'settings.validate_custom_args': {
      const req = payload as ValidateCustomArgsRequest
      const res: CustomArgsValidationResult = {
        discoveryAcceptedTokens: req.discoveryArgs.split(/\s+/).filter(Boolean),
        discoveryWarnings: [],
        downloadAcceptedTokens: req.downloadArgs.split(/\s+/).filter(Boolean),
        downloadWarnings: [],
        redactedDiscoveryPreview: req.discoveryArgs,
        redactedDownloadPreview: req.downloadArgs,
      }
      return res as TRes
    }

    case 'auth.open_interactive':
    case 'auth.import_cookies': {
      const req = payload as OpenInteractiveAuthRequest | ImportCookieTextRequest
      const cur = req.platform === 'youtube' ? stateYtAuth : stateXAuth
      const browser = !('cookieText' in req)
      const again = 'profileId' in req ? cur.profiles.find((p) => p.profileId === req.profileId) : undefined
      const label = again?.label ?? ('accountLabel' in req ? req.accountLabel.trim() || 'Main' : `Account ${cur.profiles.length + 1}`)
      const id = again?.profileId ?? (label.toLowerCase().replace(/[^a-z0-9]/g, '') || 'acct')
      const profiles = cur.profiles.some((p) => p.profileId === id)
        ? cur.profiles.map((p) => ({ ...p, isActive: p.profileId === id, sessionState: p.profileId === id && browser ? ('ready' as const) : p.sessionState }))
        : [...cur.profiles.map((p) => ({ ...p, isActive: false })), mockAccount({ profileId: id, platform: req.platform, label, isActive: true, displayName: browser ? label : null, source: browser ? 'browser' : 'imported', sessionState: browser ? 'ready' : 'imported', lastRenewedAtUtc: browser ? new Date().toISOString() : null })]
      const next: AccountAuthStatus = { ...cur, activeProfileId: id, hasSavedCookie: true, cookieCount: 34, hasValidAuthMarker: true, updatedAtText: new Date().toISOString(), profiles }
      if (req.platform === 'youtube') stateYtAuth = next
      else stateXAuth = next
      return { status: next, importResult: { success: true, profileId: id, importedCookieCount: 34, errorCode: null, errorDetail: null }, nextStep: null } satisfies AuthOperationResponse as TRes
    }

    case 'auth.switch_profile': {
      const req = payload as SwitchAccountProfileRequest
      const cur = req.platform === 'youtube' ? stateYtAuth : stateXAuth
      const next: AccountAuthStatus = { ...cur, activeProfileId: req.profileId, profiles: cur.profiles.map((p) => ({ ...p, isActive: p.profileId === req.profileId })) }
      if (req.platform === 'youtube') stateYtAuth = next
      else stateXAuth = next
      return { status: next, importResult: null, nextStep: null } satisfies AuthOperationResponse as TRes
    }

    case 'auth.renew_profile': {
      const req = payload as RenewAccountProfileRequest
      const cur = req.platform === 'youtube' ? stateYtAuth : stateXAuth
      const next: AccountAuthStatus = { ...cur, profiles: cur.profiles.map((p) => (p.profileId === req.profileId && p.sessionState === 'ready' ? { ...p, lastRenewedAtUtc: new Date().toISOString() } : p)) }
      if (req.platform === 'youtube') stateYtAuth = next
      else stateXAuth = next
      return { status: next, importResult: null, nextStep: null } satisfies AuthOperationResponse as TRes
    }

    case 'auth.delete_profile':
    case 'auth.rename_profile': {
      const req = payload as DeleteAccountProfileRequest | RenameAccountProfileRequest
      const cur = req.platform === 'youtube' ? stateYtAuth : stateXAuth
      const profiles = 'label' in req
        ? cur.profiles.map((p) => (p.profileId === req.profileId ? { ...p, label: req.label.trim() || p.displayName || p.label } : p))
        : cur.profiles.filter((p) => p.profileId !== req.profileId)
      const active = profiles.find((p) => p.isActive) ?? profiles[0]
      const next: AccountAuthStatus = { ...cur, profiles, activeProfileId: active?.profileId ?? null, hasSavedCookie: active !== undefined, hasValidAuthMarker: active !== undefined }
      if (req.platform === 'youtube') stateYtAuth = next
      else stateXAuth = next
      return { status: next, importResult: null, nextStep: null } satisfies AuthOperationResponse as TRes
    }

    case 'auth.set_sabr': {
      const req = payload as ToggleSabrFlagRequest
      const cur = req.platform === 'youtube' ? stateYtAuth : stateXAuth
      const next: AccountAuthStatus = { ...cur, sabrOnly: req.sabrOnly, profiles: cur.profiles.map((p) => (p.profileId === req.profileId ? { ...p, sabrOnly: req.sabrOnly } : p)) }
      if (req.platform === 'youtube') stateYtAuth = next
      else stateXAuth = next
      return { status: next, importResult: null, nextStep: null } satisfies AuthOperationResponse as TRes
    }

    case 'gatekeeper.resume': {
      stateGatekeeper = { pausedByRateLimit: false, reasonCode: null, trippedAtUtc: null }
      push('gatekeeper.changed', stateGatekeeper)
      return stateGatekeeper as TRes
    }

    case 'toolchain.inspect':
      return stateTools as TRes

    case 'toolchain.check_ytdlp':
    case 'toolchain.check_tool': {
      const req = payload as CheckToolUpdateRequest
      await wait(240)
      const kind = req.toolKind ?? 'yt_dlp'
      const current = stateTools.find((t) => t.kind === kind && (kind !== 'yt_dlp' || t.ytDlpCore === req.channel))?.version ?? null
      if (kind === 'yt_dlp') {
        const latestMap: Record<string, string> = { sabr: '2026.11.12', stable: '2026.10.24', nightly: '2026.11.18', master: '2026.11.19' }
        const latest = latestMap[req.channel] ?? '2026.11.12'
        const res: ToolReleaseCheckResult = {
          kind,
          channel: req.channel,
          currentVersion: current,
          latestVersion: latest,
          updateAvailable: latest !== current,
          downloadUrl: 'https://example.invalid/yt-dlp.exe',
          releaseNotesUrl: null,
          rateLimited: false,
          rateLimitResetSeconds: null,
          fromCache: false,
          checkedAtUtc: new Date().toISOString(),
          latestIncompatible: false,
          statusCode: null,
          expectedSha256: null,
          verdict: latest === current ? 'up_to_date' : 'update',
          latestReleaseTag: latest,
          latestPublishedAtUtc: null,
        }
        return res as TRes
      }
      const companionLatest: Partial<Record<ExternalToolKind, { latest: string; url: string }>> = {
        ffmpeg: { latest: '20261115', url: 'https://example.invalid/ffmpeg-win64-gpl.zip' },
        deno: { latest: '2.9.8', url: 'https://example.invalid/deno-x86_64-pc-windows-msvc.zip' },
        atomic_parsley: { latest: '20240608.083822', url: 'https://example.invalid/AtomicParsleyWindows.zip' },
        pot_provider: { latest: '2.0.3', url: 'https://example.invalid/bgutil-ytdlp-pot-provider.zip' },
      }
      const meta = companionLatest[kind] ?? { latest: current ?? '1.0.0', url: 'https://example.invalid/tool.zip' }
      const res: ToolReleaseCheckResult = {
        kind,
        channel: 'stable',
        currentVersion: current,
        latestVersion: meta.latest,
        updateAvailable: current !== meta.latest,
        downloadUrl: meta.url,
        releaseNotesUrl: null,
        rateLimited: false,
        rateLimitResetSeconds: null,
        fromCache: false,
        checkedAtUtc: new Date().toISOString(),
        latestIncompatible: false,
        statusCode: null,
        expectedSha256: null,
        verdict: current === meta.latest ? 'up_to_date' : 'update',
        latestReleaseTag: meta.latest,
        latestPublishedAtUtc: null,
      }
      return res as TRes
    }

    case 'toolchain.update_ytdlp_online':
    case 'toolchain.update_tool_online': {
      const req = payload as ApplyOnlineYtDlpUpdateRequest
      const kind = req.toolKind ?? 'yt_dlp'
      const totalBytes = kind === 'ffmpeg' ? 201_948_482 : 18_432_000
      for (const ratio of [0.25, 0.55, 0.85, 1.0]) {
        await wait(140)
        if (cancelledRequests.has(requestId)) {
          cancelledRequests.delete(requestId)
          throw new HostRpcError('request_cancelled')
        }
        push(TOOLCHAIN_PROGRESS_PUSH_TOPIC, {
          kind,
          phase: 'downloading',
          downloadedBytes: Math.round(totalBytes * ratio),
          totalBytes,
          progressRatio: ratio,
          speedBytesPerSec: 12_800_000,
          ytDlpCore: kind === 'yt_dlp' ? req.channel : null,
        } satisfies ToolDownloadProgressPayload)
      }
      push(TOOLCHAIN_PROGRESS_PUSH_TOPIC, {
        kind,
        phase: 'verifying',
        downloadedBytes: totalBytes,
        totalBytes,
        progressRatio: 1,
        speedBytesPerSec: null,
        ytDlpCore: kind === 'yt_dlp' ? req.channel : null,
      } satisfies ToolDownloadProgressPayload)
      await wait(100)
      push(TOOLCHAIN_PROGRESS_PUSH_TOPIC, {
        kind,
        phase: 'installing',
        downloadedBytes: totalBytes,
        totalBytes,
        progressRatio: 1,
        speedBytesPerSec: null,
        ytDlpCore: kind === 'yt_dlp' ? req.channel : null,
      } satisfies ToolDownloadProgressPayload)
      await wait(100)
      if (cancelledRequests.has(requestId)) {
        cancelledRequests.delete(requestId)
        throw new HostRpcError('request_cancelled')
      }
      const ytVerMap: Record<string, string> = { sabr: '2026.11.12', stable: '2026.10.24', nightly: '2026.11.18', master: '2026.11.19' }
      const companionVerMap: Partial<Record<ExternalToolKind, string>> = {
        ffmpeg: '20261115',
        deno: '2.9.8',
        atomic_parsley: '20240608.083822',
        pot_provider: '2.0.3',
      }
      const ver = kind === 'yt_dlp'
        ? (ytVerMap[req.channel] ?? '2026.11.12')
        : (companionVerMap[kind] ?? '1.0.0')
      stateTools = stateTools.map((t) => (
        t.kind === kind && (kind !== 'yt_dlp' || t.ytDlpCore === req.channel)
          ? {
              ...t,
              exists: true,
              version: ver,
              compatible: true,
              statusCode: kind === 'pot_provider' ? 'pot_healthy' : null,
              channel: kind === 'yt_dlp' ? req.channel : null,
            }
          : t
      ))
      push('toolchain.updated', stateTools)
      if (kind === 'pot_provider') {
        statePot = { ...statePot, serverRunning: true, denoReady: true, version: ver, statusCode: 'pot_healthy' }
        push('pot.updated', statePot)
      }
      return stateTools.find((t) => t.kind === kind && (kind !== 'yt_dlp' || t.ytDlpCore === req.channel)) as TRes
    }

    case 'toolchain.import_local': {
      const req = payload as ImportLocalToolRequest
      stateTools = stateTools.map((t) => (
        t.kind === req.toolKind && (req.toolKind !== 'yt_dlp' || t.ytDlpCore === req.channel)
          ? {
              ...t,
              executablePath: req.filePath,
              exists: true,
              version: req.toolKind === 'pot_provider' ? '2.0.3' : '2026.11.15-local',
              compatible: true,
              statusCode: req.toolKind === 'pot_provider' ? 'pot_healthy' : t.statusCode,
              channel: req.toolKind === 'yt_dlp' ? 'local' : null,
            }
          : t
      ))
      push('toolchain.updated', stateTools)
      if (req.toolKind === 'pot_provider') {
        statePot = { ...statePot, serverRunning: true, denoReady: true, version: '2.0.3', statusCode: 'pot_healthy' }
        push('pot.updated', statePot)
      }
      return stateTools.find((t) => t.kind === req.toolKind && (req.toolKind !== 'yt_dlp' || t.ytDlpCore === req.channel)) as TRes
    }

    case 'pot.probe':
    case 'pot.invalidate_cache':
    case 'pot.repair':
    case 'pot.restart': {
      await wait(200)
      statePot = { ...POT, serverRunning: true, denoReady: true, statusCode: 'pot_healthy' }
      stateTools = stateTools.map((t) => (t.kind === 'pot_provider' ? { ...t, exists: true, compatible: true, statusCode: 'pot_healthy' } : t))
      push('toolchain.updated', stateTools)
      push('pot.updated', statePot)
      return statePot as TRes
    }

    case 'media.inspect': {
      const req = payload as InspectMediaFileRequest
      await wait(240)
      const report: MediaInspectionReport = {
        filePath: req.filePath,
        containerFormat: 'Matroska / WebM',
        fileSizeBytes: 1.24e9,
        durationSeconds: 768,
        bitRate: 12900000,
        streamCount: 5,
        chapterCount: 6,
        embeddedPictureCount: 1,
        streams: [
          { index: 0, codecType: 'video', codecName: 'vp9', profile: 'Profile 2', width: 3840, height: 2160, effectiveShortEdge: 2160, pixelFormat: 'yuv420p10le', colorSpace: 'bt2020nc', colorTransfer: 'smpte2084', colorPrimaries: 'bt2020', sampleRate: null, channels: null, language: null, attachedPic: false, frameRate: 59.94, bitDepth: 10, dolbyVisionProfile: null, maxLuminanceNits: 1000 },
          { index: 1, codecType: 'audio', codecName: 'opus', profile: null, width: null, height: null, effectiveShortEdge: null, pixelFormat: null, colorSpace: null, colorTransfer: null, colorPrimaries: null, sampleRate: 48000, channels: 2, language: 'eng', attachedPic: false, frameRate: null, bitDepth: null, dolbyVisionProfile: null, maxLuminanceNits: null },
          { index: 2, codecType: 'audio', codecName: 'opus', profile: null, width: null, height: null, effectiveShortEdge: null, pixelFormat: null, colorSpace: null, colorTransfer: null, colorPrimaries: null, sampleRate: 48000, channels: 2, language: 'zho', attachedPic: false, frameRate: null, bitDepth: null, dolbyVisionProfile: null, maxLuminanceNits: null },
          { index: 3, codecType: 'subtitle', codecName: 'subrip', profile: null, width: null, height: null, effectiveShortEdge: null, pixelFormat: null, colorSpace: null, colorTransfer: null, colorPrimaries: null, sampleRate: null, channels: null, language: 'zho', attachedPic: false, frameRate: null, bitDepth: null, dolbyVisionProfile: null, maxLuminanceNits: null },
          { index: 4, codecType: 'subtitle', codecName: 'subrip', profile: null, width: null, height: null, effectiveShortEdge: null, pixelFormat: null, colorSpace: null, colorTransfer: null, colorPrimaries: null, sampleRate: null, channels: null, language: 'eng', attachedPic: false, frameRate: null, bitDepth: null, dolbyVisionProfile: null, maxLuminanceNits: null },
        ],
        tags: {
          title: 'Aurora over Lofoten — 4K HDR Timelapse',
          artist: 'Arctic Frames',
          date: '2026-10-02',
          encoder: 'Lavf61.7.100',
        },
        conflicts: [],
        budgetExceededWarning: false,
        inspectedAtUtc: new Date().toISOString(),
      }
      return report as TRes
    }

    case 'media.export_report': {
      const req = payload as ExportMediaReportRequest
      return { outputPath: req.outputJsonPath } satisfies ExportPathResponse as TRes
    }

    case 'diagnostics.export_bug_bundle': {
      const req = payload as ExportBugBundleRequest
      return { outputPath: req.outputZipPath } satisfies ExportPathResponse as TRes
    }

    case 'diagnostics.open_logs_dir': {
      return { outputPath: `${MOCK_DOWNLOAD_DIR}\\logs` } satisfies ExportPathResponse as TRes
    }

    case 'notifications.mark_all_read': {
      stateNotifs = stateNotifs.map((n) => ({ ...n, isRead: true }))
      push('notifications.updated', stateNotifs)
      return stateNotifs as TRes
    }

    case 'notifications.delete': {
      const { id } = payload as DeleteNotificationsRequest
      stateNotifs = id === null ? [] : stateNotifs.filter((n) => n.id !== id)
      push('notifications.updated', stateNotifs)
      return stateNotifs as TRes
    }

    case 'legacy.import': {
      const req = payload as ImportLegacyDataRequest
      void req
      return { importedSettings: true, ignoredLegacyKeys: [], importedTaskCount: 4, skippedTaskCount: 0, settings: stateSettings } satisfies LegacyImportResult as TRes
    }

    case 'dialog.pick_fs': {
      const req = payload as PickFileSystemRequest
      if (req.mode === 'folder') return { cancelled: false, selectedPath: `${MOCK_DOWNLOAD_DIR}\\FluentYTDL` } satisfies PickFileSystemResponse as TRes
      if (req.mode === 'save_file') return { cancelled: false, selectedPath: `${MOCK_DOWNLOAD_DIR}\\${req.defaultFileName ?? 'export.zip'}` } satisfies PickFileSystemResponse as TRes
      return { cancelled: false, selectedPath: `${MOCK_DOWNLOAD_DIR}\\Aurora over Lofoten — 4K HDR Timelapse.mkv` } satisfies PickFileSystemResponse as TRes
    }

    case 'window.dropped_file': {
      return { path: `${MOCK_DOWNLOAD_DIR}\\Aurora over Lofoten — 4K HDR Timelapse.mkv` } satisfies DroppedFileResponse as TRes
    }

    case 'window.open_detached': {
      return { outputPath: 'ok' } satisfies ExportPathResponse as TRes
    }

    default:
      return undefined as TRes
  }
}
