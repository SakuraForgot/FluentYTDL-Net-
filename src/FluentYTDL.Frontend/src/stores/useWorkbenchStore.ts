import { create } from 'zustand'
import type {
  BatchParseResult,
  CanonicalMedia,
  ChannelTabKind,
  EffectiveIntent,
  EnqueueBatchRequest,
  EnqueueBatchResponse,
  EnqueueSingleRequest,
  ExecutionPlan,
  ExtractSingleRequest,
  ExtractSingleResponse,
  GlobalDefaultsConfig,
  MediaSummary,
  ParsedUrlTarget,
  ParseInputRequest,
  PlaylistStreamBatchPayload,
  PlaylistStreamSummary,
  ProbeThumbnailsRequest,
  ProbeThumbnailsResponse,
  ResolvePlanRequest,
  ResolvePlanResponse,
  StartPlaylistStreamRequest,
  TaskRecord,
} from '../contracts/generated'
import { cancelRequest, HostRpcError, invokeCommand, invokeCommandWithHandle, onHostPush } from '../services/hostBridge'
import {
  applyConfigToDefaults,
  cloneConfig,
  configFromDefaults,
  configFromIntent,
  configsEqual,
  configToLayer,
  createDefaultConfig,
  fitConfigToMedia,
  toBaseline,
  type ConfigMode,
  type MediaConfig,
} from '../domain/mediaConfig'
import { maxNominalTier } from '../domain/mediaFacts'
import { t } from '../i18n'
import { presentDiagnosisOrRejectionCode, presentRpcError } from '../presentation/diagnostics'
import { registerPresetDefaultsSync, useAppStore } from './useAppStore'
import { useTasksStore } from './useTasksStore'

export type WorkbenchMode = 'empty' | 'loading' | 'single' | 'list'
export type ListKind = 'playlist' | 'channel' | 'batch'

interface ChannelTabSnapshot {
  tab: ChannelTabKind
  items: MediaSummary[]
  selectedIds: Set<string>
  playlistTitle: string | null
  playlistUploader: string | null
}

const MODE_STORAGE_KEY = 'fytdl.configMode'
const MAX_ITEM_MEDIA_CACHE = 120

function loadSavedMode(): ConfigMode {
  if (typeof localStorage === 'undefined') return 'standard'
  return localStorage.getItem(MODE_STORAGE_KEY) === 'pro' ? 'pro' : 'standard'
}

export function savePreferredMode(mode: ConfigMode): void {
  if (typeof localStorage !== 'undefined') localStorage.setItem(MODE_STORAGE_KEY, mode)
}

function isChannelTarget(target: ParsedUrlTarget | null | undefined): boolean {
  return Boolean(target && (target.targetKind === 'yt_channel' || target.targetKind === 'yt_custom_path'))
}

function normalizeChannelTab(tab: ChannelTabKind | null | undefined): ChannelTabKind {
  return tab === 'shorts' || tab === 'streams' ? tab : 'videos'
}

function buildChannelTabUrl(baseUrl: string, tab: ChannelTabKind): string {
  try {
    const u = new URL(baseUrl)
    const cleaned = u.pathname
      .replace(/\/+$/, '')
      .replace(/\/(videos|shorts|streams|releases|playlists|podcasts|featured)$/i, '')
    u.pathname = `${cleaned}/${tab}`
    u.search = ''
    return u.toString()
  } catch {
    return baseUrl
  }
}

function getEffectiveYtContext() {
  const { youtubeAuth, settings } = useAppStore.getState()
  const ytValid = Boolean(youtubeAuth?.hasSavedCookie && youtubeAuth?.hasValidAuthMarker)
  const profileId =
    youtubeAuth?.profiles.find((p) => p.isActive)?.profileId ??
    youtubeAuth?.activeProfileId ??
    youtubeAuth?.profiles[0]?.profileId ??
    null
  const guest = Boolean(settings?.temporaryAnonymousMode) || !ytValid
  return { ytValid, profileId, guest }
}

function computeChannelGroupKey(target: ParsedUrlTarget | null): string | null {
  if (!isChannelTarget(target)) return null
  const channelKey = (target!.channelIdentifier || buildChannelTabUrl(target!.normalizedUrl, 'videos')).toLowerCase()
  const { guest, profileId } = getEffectiveYtContext()
  const authKey = guest ? 'guest' : `acct:${profileId ?? 'none'}`
  return `${target!.platform}|${channelKey}|${authKey}`
}

let detectSeq = 0
let detectTimer: number | null = null
let singleResolveSeq = 0
let inspectedResolveSeq = 0
let replanTimer: number | null = null
let replanSeq = 0

let activeStreamRequestId: string | null = null
let streamSeq = 0
let cachedCompoundListUrl: string | null = null
let cachedCompoundListComplete = false
const channelTabCache = new Map<string, ChannelTabSnapshot>()
let currentChannelGroupKey: string | null = null
const probingMediaIds = new Set<string>()
let pushBound = false
let prefetchRunning = false
let prefetchTimer: number | null = null
let activePrefetchRequestId: string | null = null
let prefetchGeneration = 0
export function filterPlaylistItems<T extends { title: string; mediaId: string; channelName?: string | null }>(
  items: readonly T[],
  search: string,
): readonly T[] {
  const q = search.trim().toLowerCase()
  if (!q) return items
  return items.filter(
    (i) =>
      i.title.toLowerCase().includes(q) ||
      i.mediaId.toLowerCase().includes(q) ||
      (i.channelName?.toLowerCase().includes(q) ?? false),
  )
}

let visibleRange: [number, number] = [0, 7]
let pendingStreamItems: MediaSummary[] = []
let streamRafId: number | null = null
const cacheInsertOrder: string[] = []

function cancelPrefetch(): void {
  prefetchGeneration += 1
  if (prefetchTimer !== null) {
    window.clearTimeout(prefetchTimer)
    prefetchTimer = null
  }
  if (activePrefetchRequestId) {
    cancelRequest(activePrefetchRequestId)
    activePrefetchRequestId = null
  }
}

export interface WorkbenchState {
  rawInput: string
  mode: WorkbenchMode
  errorText: string | null
  parsedTargets: ParsedUrlTarget[]
  activeTarget: ParsedUrlTarget | null

  presetConfig: MediaConfig
  presetInitialized: boolean

  singleMedia: CanonicalMedia | null
  singlePlan: ExecutionPlan | null
  singleConfig: MediaConfig
  isCompound: boolean
  compoundScope: 'one' | 'list'
  reparseSourceTask: TaskRecord | null

  listKind: ListKind
  channelTab: ChannelTabKind
  playlistTitle: string | null
  playlistUploader: string | null
  channelFallbackTitle: string | null
  channelFallbackThumb: string | null
  playlistItems: MediaSummary[]
  playlistSelectedIds: Set<string>
  playlistSearch: string
  playlistStreaming: boolean
  playlistStreamId: string | null
  listResolvedAsGuest: boolean | null
  listResolvedProfileId: string | null
  coverProbing: boolean

  batchConfig: MediaConfig
  itemOverrides: Record<string, MediaConfig>
  itemMediaMap: Record<string, CanonicalMedia>
  itemPlanMap: Record<string, ExecutionPlan>

  inspectedItem: MediaSummary | null
  inspectedMedia: CanonicalMedia | null
  inspectedPlan: ExecutionPlan | null
  inspectedConfig: MediaConfig | null
  inspectingLoading: boolean

  syncPresetFromDefaults: (nextDefaults: GlobalDefaultsConfig, prevDefaults: GlobalDefaultsConfig | null) => void
  setRawInput: (val: string) => void
  setPresetConfig: (cfg: MediaConfig) => void
  savePresetAsDefault: () => Promise<boolean>
  resetPresetToDefault: () => void
  setPlaylistSearch: (q: string) => void
  setPlaylistSelectedIds: (next: Set<string>) => void
  togglePlaylistSelect: (mediaId: string) => void
  togglePlaylistSelectAll: () => void
  updateSingleConfig: (next: MediaConfig) => Promise<void>
  updateBatchConfig: (next: MediaConfig) => void
  updateInspectedConfig: (next: MediaConfig) => Promise<void>
  analyze: () => Promise<void>
  parseAndRoute: () => Promise<void>
  switchCompoundScope: (scope: 'one' | 'list') => Promise<void>
  switchChannelTab: (tab: ChannelTabKind) => Promise<void>
  cancelPlaylistStream: () => void
  setVisibleRange: (start: number, end: number) => void
  probeMediaThumbnails: (media: CanonicalMedia | null) => Promise<void>
  inspectPlaylistItem: (item: MediaSummary, resetToList?: boolean, bypassCache?: boolean) => Promise<void>
  closeInspectorDrawer: () => void
  applyItemOverride: () => void
  clearItemOverride: (mediaId: string) => Promise<void>
  quickDownload: () => Promise<{ kind: 'single' | 'batch' | 'opened_list'; count: number } | null>
  enqueueSingle: () => Promise<boolean>
  enqueueSelectedListItems: () => Promise<number>
  startReparseFromTask: (task: TaskRecord) => Promise<void>
  reparseCurrentSingle: () => Promise<void>
  reparseCurrentList: () => Promise<void>
  exitGuestModeAndReparseSingle: () => Promise<void>
  exitGuestModeAndReinspectDrawer: () => Promise<void>
  clearReparseSource: () => void
  resetWorkspace: (clearInput?: boolean) => void
}

async function resolveFor(media: CanonicalMedia | null, cfg: MediaConfig): Promise<ExecutionPlan | null> {
  const res = await invokeCommand<ResolvePlanRequest, ResolvePlanResponse>('plan.resolve', {
    media,
    baseConfig: null,
    presetOverride: configToLayer(cfg),
    batchOverride: null,
    itemOverride: null,
  })
  return res.plan
}

function initSingleConfig(base: MediaConfig, media: CanonicalMedia): MediaConfig {
  const cfg = cloneConfig(base)
  cfg.mode = loadSavedMode()
  if (!cfg.clip.on) {
    cfg.clip = { on: false, start: 0, end: Math.max(1, Math.round(media.summary.durationSeconds ?? 60)), precise: false }
  }
  return cfg
}

function resolvePlaylistStreamUrl(target: ParsedUrlTarget): string {
  if (target.listKind === 'mix_radio') return target.normalizedUrl
  if (target.listId && target.platform === 'youtube') {
    return `https://www.youtube.com/playlist?list=${encodeURIComponent(target.listId)}`
  }
  return target.normalizedUrl
}

function updateChannelFallbacks(): void {
  const st = useWorkbenchStore.getState()
  if (st.listKind !== 'channel') return
  const updates: Partial<WorkbenchState> = {}
  if (!st.channelFallbackTitle) {
    const candidate = st.playlistUploader || st.playlistItems.find((x) => x.channelName)?.channelName || null
    if (candidate) updates.channelFallbackTitle = candidate
  }
  if (!st.channelFallbackThumb) {
    const thumb = st.playlistItems[0]?.previewThumbnailUrl ?? null
    if (thumb) updates.channelFallbackThumb = thumb
  }
  if (Object.keys(updates).length > 0) useWorkbenchStore.setState(updates)
}

function saveCurrentChannelTabSelection(): void {
  const st = useWorkbenchStore.getState()
  if (st.listKind !== 'channel' || !currentChannelGroupKey) return
  const cached = channelTabCache.get(`${currentChannelGroupKey}|${st.channelTab}`)
  if (cached) cached.selectedIds = new Set(st.playlistSelectedIds)
}

function recordCachedItemMedia(mediaId: string, media: CanonicalMedia, plan: ExecutionPlan): void {
  const st = useWorkbenchStore.getState()
  const nextMedia = { ...st.itemMediaMap }
  const nextPlan = { ...st.itemPlanMap }

  if (!(mediaId in nextMedia)) {
    cacheInsertOrder.push(mediaId)
    while (cacheInsertOrder.length > MAX_ITEM_MEDIA_CACHE) {
      const idx = cacheInsertOrder.findIndex(
        (id) => id !== mediaId && id !== st.inspectedItem?.mediaId && !(id in st.itemOverrides),
      )
      if (idx < 0) break
      const [evictId] = cacheInsertOrder.splice(idx, 1)
      delete nextMedia[evictId]
      delete nextPlan[evictId]
    }
  }

  nextMedia[mediaId] = media
  nextPlan[mediaId] = plan
  useWorkbenchStore.setState({ itemMediaMap: nextMedia, itemPlanMap: nextPlan })
}

function flushPendingStreamItems(): void {
  if (streamRafId !== null) {
    cancelAnimationFrame(streamRafId)
    streamRafId = null
  }
  if (pendingStreamItems.length === 0) return
  const chunk = pendingStreamItems
  pendingStreamItems = []
  const st = useWorkbenchStore.getState()
  const nextSel = new Set(st.playlistSelectedIds)
  for (const item of chunk) nextSel.add(item.mediaId)
  useWorkbenchStore.setState({
    playlistItems: st.playlistItems.concat(chunk),
    playlistSelectedIds: nextSel,
  })
}

async function pumpPrefetch(): Promise<void> {
  const st0 = useWorkbenchStore.getState()
  const { guest, profileId } = getEffectiveYtContext()
  const listAuthStale =
    st0.mode === 'list' &&
    st0.listResolvedAsGuest !== null &&
    (st0.activeTarget?.platform === 'youtube' || st0.playlistItems.some((i) => i.platform === 'youtube')) &&
    (st0.listResolvedAsGuest !== guest || (!guest && st0.listResolvedProfileId !== profileId))

  if (prefetchRunning || st0.mode !== 'list' || st0.playlistStreaming) return
  prefetchRunning = true
  const gen = prefetchGeneration
  try {
    while (gen === prefetchGeneration) {
      const st = useWorkbenchStore.getState()
      if (st.mode !== 'list' || st.playlistStreaming || st.inspectingLoading || listAuthStale) break
      const items = filterPlaylistItems(st.playlistItems, st.playlistSearch)
      const [start, end] = visibleRange
      const candidates = items.slice(Math.max(0, start), Math.min(items.length, end + 2))
      const targetItem = candidates.find((it) => !st.itemMediaMap[it.mediaId])
      if (!targetItem) break
      const cfg = st.itemOverrides[targetItem.mediaId] ?? st.batchConfig
      const handle = invokeCommandWithHandle<ExtractSingleRequest, ExtractSingleResponse>(
        'extract.single',
        { url: targetItem.canonicalUrl, bypassCache: false, presetOverride: configToLayer(cfg), itemOverride: null },
        { timeoutMs: 30_000 },
      )
      activePrefetchRequestId = handle.requestId
      try {
        const res = await handle.promise
        if (gen !== prefetchGeneration || useWorkbenchStore.getState().mode !== 'list') break
        recordCachedItemMedia(targetItem.mediaId, res.media, res.plan)
      } catch {
        break
      } finally {
        if (activePrefetchRequestId === handle.requestId) activePrefetchRequestId = null
      }
    }
  } finally {
    prefetchRunning = false
    const stEnd = useWorkbenchStore.getState()
    if (gen !== prefetchGeneration && stEnd.mode === 'list' && !stEnd.playlistStreaming && !stEnd.inspectingLoading) {
      schedulePrefetch(50)
    }
  }
}

function schedulePrefetch(delayMs = 150): void {
  if (prefetchTimer !== null) window.clearTimeout(prefetchTimer)
  prefetchTimer = window.setTimeout(() => {
    prefetchTimer = null
    void pumpPrefetch()
  }, delayMs)
}

function ensureStreamListener(): void {
  if (pushBound) return
  pushBound = true

  onHostPush<PlaylistStreamBatchPayload>('playlist.batch', (batch) => {
    const st = useWorkbenchStore.getState()
    if (batch.streamId !== st.playlistStreamId) return
    const updates: Partial<WorkbenchState> = {}
    if (batch.playlistTitle && !st.playlistTitle) updates.playlistTitle = batch.playlistTitle
    if (batch.playlistUploader && !st.playlistUploader) updates.playlistUploader = batch.playlistUploader
    if (Object.keys(updates).length > 0) useWorkbenchStore.setState(updates)

    if (batch.items.length > 0) {
      for (const item of batch.items) pendingStreamItems.push(item)
      if (batch.isComplete) flushPendingStreamItems()
      else if (streamRafId === null) streamRafId = requestAnimationFrame(flushPendingStreamItems)
    }
    updateChannelFallbacks()

    if (batch.isComplete) {
      flushPendingStreamItems()
      updateChannelFallbacks()
      useWorkbenchStore.setState({ playlistStreaming: false })
      const now = useWorkbenchStore.getState()
      if (batch.errorCode && batch.errorCode !== 'cancelled') {
        cachedCompoundListComplete = false
        useWorkbenchStore.setState({
          errorText: presentDiagnosisOrRejectionCode(batch.errorCode) ?? t('ipcError.ipc_command_failed'),
        })
      } else if (!batch.errorCode) {
        useWorkbenchStore.setState({ errorText: null })
        cachedCompoundListComplete = true
        if (now.listKind === 'channel' && currentChannelGroupKey) {
          channelTabCache.set(`${currentChannelGroupKey}|${now.channelTab}`, {
            tab: now.channelTab,
            items: now.playlistItems.slice(),
            selectedIds: new Set(now.playlistSelectedIds),
            playlistTitle: now.playlistTitle,
            playlistUploader: now.playlistUploader,
          })
        }
        schedulePrefetch(80)
      }
    }
  })
}

async function ensureParsed(): Promise<ParsedUrlTarget[]> {
  const trimmed = useWorkbenchStore.getState().rawInput.trim()
  if (!trimmed) {
    useWorkbenchStore.setState({ parsedTargets: [] })
    return []
  }
  const res = await invokeCommand<ParseInputRequest, BatchParseResult>('url.parse', { rawInput: trimmed })
  const targets = [...res.targets]
  useWorkbenchStore.setState({ parsedTargets: targets })
  return targets
}

async function extractSingleTarget(url: string, seedConfig: MediaConfig, bypassCache = false): Promise<void> {
  useWorkbenchStore.setState({ mode: 'loading', errorText: null })
  try {
    const res = await invokeCommand<ExtractSingleRequest, ExtractSingleResponse>(
      'extract.single',
      { url, bypassCache, presetOverride: configToLayer(seedConfig), itemOverride: null },
      { timeoutMs: 90_000 },
    )
    const fitted = initSingleConfig(seedConfig, res.media)
    useWorkbenchStore.setState({
      activeTarget: res.target,
      singleMedia: res.media,
      singleConfig: fitted,
      singlePlan: res.plan,
      mode: 'single',
    })
    if (!configsEqual(fitted, seedConfig)) {
      await useWorkbenchStore.getState().updateSingleConfig(fitted)
    }
  } catch (err) {
    useWorkbenchStore.setState({ errorText: presentRpcError(err), mode: 'empty' })
  }
}

async function startPlaylistStream(
  url: string,
  kind: ListKind = 'playlist',
  options?: { preserveChannelContext?: boolean; bypassCache?: boolean },
): Promise<void> {
  ensureStreamListener()
  useWorkbenchStore.getState().cancelPlaylistStream()

  const st = useWorkbenchStore.getState()
  const preserveChannel = Boolean(options?.preserveChannelContext && kind === 'channel')
  const streamId = `pl_${Date.now().toString(36)}_${++streamSeq}`
  const { guest, profileId } = getEffectiveYtContext()

  const updates: Partial<WorkbenchState> = {
    playlistStreamId: streamId,
    listKind: kind,
    listResolvedAsGuest: guest,
    listResolvedProfileId: profileId,
    playlistTitle: null,
    playlistUploader: null,
    playlistItems: [],
    playlistSelectedIds: new Set(),
    playlistSearch: '',
    inspectedItem: null,
    inspectedMedia: null,
    inspectedPlan: null,
    inspectedConfig: null,
    playlistStreaming: true,
    mode: 'list',
    errorText: null,
  }

  if (!preserveChannel) {
    updates.batchConfig = cloneConfig(toBaseline(st.presetConfig))
    updates.itemOverrides = {}
    updates.itemMediaMap = {}
    updates.itemPlanMap = {}
    cacheInsertOrder.length = 0
    updates.channelFallbackTitle = null
    updates.channelFallbackThumb = null
    channelTabCache.clear()
    currentChannelGroupKey = kind === 'channel' ? computeChannelGroupKey(st.activeTarget) : null
  } else if (!currentChannelGroupKey) {
    currentChannelGroupKey = computeChannelGroupKey(st.activeTarget)
  }

  visibleRange = [0, 7]
  useWorkbenchStore.setState(updates)

  const handle = invokeCommandWithHandle<StartPlaylistStreamRequest, PlaylistStreamSummary>(
    'extract.playlist_stream',
    { url, streamId, bypassCache: Boolean(options?.bypassCache) },
    { timeoutMs: 600_000 },
  )
  activeStreamRequestId = handle.requestId

  try {
    await handle.promise
  } catch (err) {
    if (useWorkbenchStore.getState().playlistStreamId !== streamId) return
    const isCancelled =
      (err instanceof HostRpcError && err.code === 'request_cancelled') ||
      (err instanceof Error && err.message.includes('request_cancelled'))
    if (!isCancelled) {
      useWorkbenchStore.setState({ errorText: presentRpcError(err) })
    }
  } finally {
    if (useWorkbenchStore.getState().playlistStreamId === streamId) {
      useWorkbenchStore.setState({ playlistStreaming: false })
    }
    if (activeStreamRequestId === handle.requestId) activeStreamRequestId = null
  }
}

function startBatchList(targets: readonly ParsedUrlTarget[]): void {
  const st = useWorkbenchStore.getState()
  st.cancelPlaylistStream()
  const { guest, profileId } = getEffectiveYtContext()
  cacheInsertOrder.length = 0
  channelTabCache.clear()
  currentChannelGroupKey = null
  visibleRange = [0, 7]

  const summaries: MediaSummary[] = targets.map((t, i) => ({
    mediaId: t.videoId ?? `batch_${i + 1}`,
    platform: t.platform,
    canonicalUrl: t.normalizedUrl,
    title: t.originalInput,
    channelName: null,
    channelId: null,
    durationSeconds: null,
    liveState: 'not_live',
    previewThumbnailUrl: null,
    playlistIndex: i + 1,
    availabilityCode: null,
  }))

  useWorkbenchStore.setState({
    listKind: 'batch',
    listResolvedAsGuest: guest,
    listResolvedProfileId: profileId,
    batchConfig: cloneConfig(toBaseline(st.presetConfig)),
    itemOverrides: {},
    itemMediaMap: {},
    itemPlanMap: {},
    channelFallbackTitle: null,
    channelFallbackThumb: null,
    inspectedItem: null,
    inspectedMedia: null,
    inspectedPlan: null,
    inspectedConfig: null,
    playlistSearch: '',
    playlistStreaming: false,
    playlistItems: summaries,
    playlistSelectedIds: new Set(summaries.map((s) => s.mediaId)),
    mode: 'list',
  })
  void pumpPrefetch()
}

export const useWorkbenchStore = create<WorkbenchState>((set, get) => ({
  rawInput: '',
  mode: 'empty',
  errorText: null,
  parsedTargets: [],
  activeTarget: null,

  presetConfig: createDefaultConfig(),
  presetInitialized: false,

  singleMedia: null,
  singlePlan: null,
  singleConfig: createDefaultConfig(),
  isCompound: false,
  compoundScope: 'one',
  reparseSourceTask: null,

  listKind: 'playlist',
  channelTab: 'videos',
  playlistTitle: null,
  playlistUploader: null,
  channelFallbackTitle: null,
  channelFallbackThumb: null,
  playlistItems: [],
  playlistSelectedIds: new Set(),
  playlistSearch: '',
  playlistStreaming: false,
  playlistStreamId: null,
  listResolvedAsGuest: null,
  listResolvedProfileId: null,
  coverProbing: false,

  batchConfig: createDefaultConfig(),
  itemOverrides: {},
  itemMediaMap: {},
  itemPlanMap: {},

  inspectedItem: null,
  inspectedMedia: null,
  inspectedPlan: null,
  inspectedConfig: null,
  inspectingLoading: false,

  syncPresetFromDefaults: (nextDefaults, prevDefaults) => {
    const st = get()
    const prevSaved = prevDefaults ? configFromDefaults(prevDefaults) : null
    const wasDirty = prevSaved ? !configsEqual(toBaseline(st.presetConfig), prevSaved) : false
    if (!st.presetInitialized || !wasDirty) {
      set({ presetConfig: configFromDefaults(nextDefaults), presetInitialized: true })
    }
  },

  setRawInput: (rawInput) => {
    set({ rawInput })
    if (detectTimer !== null) window.clearTimeout(detectTimer)
    const trimmed = rawInput.trim()
    if (!trimmed) {
      set({ parsedTargets: [] })
      return
    }
    const seq = ++detectSeq
    detectTimer = window.setTimeout(async () => {
      try {
        const res = await invokeCommand<ParseInputRequest, BatchParseResult>('url.parse', { rawInput: trimmed })
        if (seq === detectSeq) set({ parsedTargets: [...res.targets] })
      } catch {
        // ignore transient typing errors
      }
    }, 120)
  },

  setPresetConfig: (presetConfig) => set({ presetConfig }),

  savePresetAsDefault: async () => {
    const appStore = useAppStore.getState()
    if (!appStore.settings) return false
    const nextDefaults = applyConfigToDefaults(appStore.settings.defaultPreset, get().presetConfig)
    await appStore.saveSettings({ ...appStore.settings, defaultPreset: nextDefaults })
    set({ presetConfig: configFromDefaults(nextDefaults) })
    return true
  },

  resetPresetToDefault: () => {
    const d = useAppStore.getState().settings?.defaultPreset
    set({ presetConfig: d ? configFromDefaults(d) : createDefaultConfig() })
  },

  setPlaylistSearch: (playlistSearch) => set({ playlistSearch }),

  setPlaylistSelectedIds: (playlistSelectedIds) => {
    set({ playlistSelectedIds })
    saveCurrentChannelTabSelection()
  },

  togglePlaylistSelect: (mediaId) => {
    const next = new Set(get().playlistSelectedIds)
    if (next.has(mediaId)) next.delete(mediaId)
    else next.add(mediaId)
    set({ playlistSelectedIds: next })
    saveCurrentChannelTabSelection()
  },

  togglePlaylistSelectAll: () => {
    // Acts on the rows the user can see: with a filter on, hidden videos keep their state.
    const { playlistItems, playlistSelectedIds, playlistSearch } = get()
    const shown = filterPlaylistItems(playlistItems, playlistSearch)
    const allSel = shown.length > 0 && shown.every((i) => playlistSelectedIds.has(i.mediaId))
    const next = new Set(playlistSelectedIds)
    for (const i of shown) {
      if (allSel) next.delete(i.mediaId)
      else next.add(i.mediaId)
    }
    set({ playlistSelectedIds: next })
    saveCurrentChannelTabSelection()
  },

  updateSingleConfig: async (next) => {
    set({ singleConfig: next })
    savePreferredMode(next.mode)
    const media = get().singleMedia
    if (!media) return
    if (next.deliver === 'cover') void get().probeMediaThumbnails(media)
    const seq = ++singleResolveSeq
    try {
      const plan = await resolveFor(media, next)
      if (seq === singleResolveSeq && plan) set({ singlePlan: plan })
    } catch (err) {
      set({ errorText: presentRpcError(err) })
    }
  },

  updateBatchConfig: (next) => {
    set({ batchConfig: next })
    if (get().mode !== 'list') return
    if (replanTimer !== null) window.clearTimeout(replanTimer)
    const seq = ++replanSeq
    replanTimer = window.setTimeout(async () => {
      replanTimer = null
      const st = get()
      const loadedIds = Object.keys(st.itemMediaMap).filter((id) => !st.itemOverrides[id])
      if (loadedIds.length === 0) return

      const nextPlans = { ...st.itemPlanMap }
      let cursor = 0
      const workers = Array.from({ length: Math.min(4, loadedIds.length) }, async () => {
        while (cursor < loadedIds.length) {
          if (seq !== replanSeq) return
          const id = loadedIds[cursor++]
          const m = useWorkbenchStore.getState().itemMediaMap[id]
          if (!m) continue
          try {
            const plan = await resolveFor(m, next)
            if (seq === replanSeq && plan) nextPlans[id] = plan
          } catch {
            // ignore transient resolve errors
          }
        }
      })
      await Promise.all(workers)
      if (seq === replanSeq) set({ itemPlanMap: nextPlans })
    }, 150)
  },

  updateInspectedConfig: async (next) => {
    set({ inspectedConfig: next })
    savePreferredMode(next.mode)
    const media = get().inspectedMedia
    if (!media) return
    if (next.deliver === 'cover') void get().probeMediaThumbnails(media)
    const seq = ++inspectedResolveSeq
    try {
      const plan = await resolveFor(media, next)
      if (seq === inspectedResolveSeq && plan) set({ inspectedPlan: plan })
    } catch (err) {
      set({ errorText: presentRpcError(err) })
    }
  },

  analyze: async () => {
    ensureStreamListener()
    set({ errorText: null })
    const targets = await ensureParsed()
    const accepted = targets.filter((t) => t.accepted)
    if (accepted.length === 0) return

    if (accepted.length > 1) {
      startBatchList(accepted)
      return
    }

    const target = accepted[0]
    set({ activeTarget: target })

    if (target.targetKind === 'yt_video_in_playlist') {
      set({ isCompound: true, compoundScope: 'one' })
      await extractSingleTarget(target.normalizedUrl, cloneConfig(toBaseline(get().presetConfig)))
      return
    }

    set({ isCompound: false, compoundScope: 'one' })
    if (
      target.targetKind === 'yt_playlist' ||
      target.targetKind === 'yt_channel' ||
      target.targetKind === 'yt_custom_path' ||
      target.targetKind === 'yt_search'
    ) {
      const isChannel = isChannelTarget(target)
      const kind: ListKind = isChannel ? 'channel' : 'playlist'
      const tab = normalizeChannelTab(target.channelTab)
      set({ channelTab: tab })
      const streamUrl = isChannel ? buildChannelTabUrl(target.normalizedUrl, tab) : target.normalizedUrl
      await startPlaylistStream(streamUrl, kind)
      return
    }

    await extractSingleTarget(target.normalizedUrl, cloneConfig(toBaseline(get().presetConfig)))
  },

  parseAndRoute: async () => {
    await get().analyze()
  },

  switchCompoundScope: async (scope) => {
    set({ compoundScope: scope })
    const st = get()
    const target = st.activeTarget
    if (!target) return
    if (scope === 'list' && target.listId) {
      const plUrl = resolvePlaylistStreamUrl(target)
      if (cachedCompoundListComplete && cachedCompoundListUrl === plUrl && st.playlistItems.length > 0 && !st.errorText) {
        set({ errorText: null, mode: 'list' })
        return
      }
      cachedCompoundListUrl = plUrl
      cachedCompoundListComplete = false
      await startPlaylistStream(plUrl, 'playlist')
    } else if (scope === 'one') {
      st.cancelPlaylistStream()
      set({ errorText: null })
      if (st.singleMedia && st.singleConfig) set({ mode: 'single' })
      else await extractSingleTarget(target.normalizedUrl, cloneConfig(toBaseline(st.presetConfig)))
    }
  },

  switchChannelTab: async (tab) => {
    const nextTab = normalizeChannelTab(tab)
    const st = get()
    if (nextTab === st.channelTab && (st.playlistStreaming || !st.errorText)) return

    saveCurrentChannelTabSelection()
    set({
      inspectedItem: null,
      inspectedMedia: null,
      inspectedPlan: null,
      inspectedConfig: null,
      playlistSearch: '',
      errorText: null,
    })
    visibleRange = [0, 7]

    const nextGroupKey = computeChannelGroupKey(st.activeTarget)
    if (nextGroupKey !== currentChannelGroupKey) {
      channelTabCache.clear()
      currentChannelGroupKey = nextGroupKey
      const { guest, profileId } = getEffectiveYtContext()
      set({ listResolvedAsGuest: guest, listResolvedProfileId: profileId })
    }

    set({ channelTab: nextTab })

    if (currentChannelGroupKey) {
      const cached = channelTabCache.get(`${currentChannelGroupKey}|${nextTab}`)
      if (cached) {
        get().cancelPlaylistStream()
        set({
          playlistTitle: cached.playlistTitle,
          playlistUploader: cached.playlistUploader,
          playlistItems: cached.items.slice(),
          playlistSelectedIds: new Set(cached.selectedIds),
          playlistStreaming: false,
          mode: 'list',
        })
        schedulePrefetch(80)
        return
      }
    }

    const base = get().activeTarget?.normalizedUrl ?? get().rawInput.trim().split(/\r?\n/)[0]
    if (!base) return
    await startPlaylistStream(buildChannelTabUrl(base, nextTab), 'channel', {
      preserveChannelContext: true,
      bypassCache: false,
    })
  },

  cancelPlaylistStream: () => {
    cancelPrefetch()
    pendingStreamItems = []
    if (streamRafId !== null) {
      cancelAnimationFrame(streamRafId)
      streamRafId = null
    }
    if (activeStreamRequestId) {
      cancelRequest(activeStreamRequestId)
      activeStreamRequestId = null
    }
    set({ playlistStreamId: null, playlistStreaming: false })
  },

  setVisibleRange: (start, end) => {
    visibleRange = [start, end]
    if (!get().playlistStreaming) schedulePrefetch(180)
  },

  probeMediaThumbnails: async (media) => {
    if (!media || media.thumbnails.length === 0) return
    const mediaId = media.summary.mediaId
    if (!media.thumbnails.some((x) => x.probeState === 'unprobed')) return
    if (probingMediaIds.has(mediaId)) return

    probingMediaIds.add(mediaId)
    set({ coverProbing: probingMediaIds.size > 0 })
    try {
      const res = await invokeCommand<ProbeThumbnailsRequest, ProbeThumbnailsResponse>('cover.probe', {
        candidates: media.thumbnails,
        mediaId,
      })
      const nextThumbnails = res.candidates
      const st = get()
      if (st.singleMedia?.summary.mediaId === mediaId) {
        const updated = { ...st.singleMedia, thumbnails: nextThumbnails }
        set({ singleMedia: updated })
        if (st.singleConfig.deliver === 'cover') {
          const plan = await resolveFor(updated, st.singleConfig)
          if (plan) set({ singlePlan: plan })
        }
      }
      if (get().inspectedMedia?.summary.mediaId === mediaId && get().inspectedMedia) {
        const updated = { ...get().inspectedMedia!, thumbnails: nextThumbnails }
        set({ inspectedMedia: updated })
        const icfg = get().inspectedConfig
        if (icfg?.deliver === 'cover') {
          const plan = await resolveFor(updated, icfg)
          if (plan) set({ inspectedPlan: plan })
        }
      }
      const existingCached = get().itemMediaMap[mediaId]
      if (existingCached) {
        set({
          itemMediaMap: { ...get().itemMediaMap, [mediaId]: { ...existingCached, thumbnails: nextThumbnails } },
        })
      }
    } catch {
      // best-effort cover probing
    } finally {
      probingMediaIds.delete(mediaId)
      set({ coverProbing: probingMediaIds.size > 0 })
    }
  },

  inspectPlaylistItem: async (item, resetToList = false, bypassCache = false) => {
    const st = get()
    const existingOverride = !resetToList ? st.itemOverrides[item.mediaId] : undefined
    const seed = cloneConfig(existingOverride ?? toBaseline(st.batchConfig))
    seed.mode = loadSavedMode()

    const cached = !bypassCache ? st.itemMediaMap[item.mediaId] : undefined
    if (cached) {
      const fitted = initSingleConfig(fitConfigToMedia(seed, maxNominalTier(cached)), cached)
      set({ inspectedItem: item, inspectingLoading: false, inspectedMedia: cached, inspectedConfig: fitted })
      const plan = await resolveFor(cached, fitted)
      set({ inspectedPlan: plan })
      return
    }

    set({
      inspectedItem: item,
      inspectedMedia: null,
      inspectedPlan: null,
      inspectedConfig: null,
      inspectingLoading: true,
    })

    try {
      const res = await invokeCommand<ExtractSingleRequest, ExtractSingleResponse>(
        'extract.single',
        { url: item.canonicalUrl, bypassCache, presetOverride: configToLayer(seed), itemOverride: null },
        { timeoutMs: 90_000 },
      )
      set({
        itemMediaMap: { ...get().itemMediaMap, [item.mediaId]: res.media },
        itemPlanMap: { ...get().itemPlanMap, [item.mediaId]: res.plan },
      })
      if (get().inspectedItem?.mediaId !== item.mediaId) return
      const fitted = initSingleConfig(fitConfigToMedia(seed, maxNominalTier(res.media)), res.media)
      set({ inspectedMedia: res.media, inspectedConfig: fitted })
      const plan = await resolveFor(res.media, fitted)
      set({ inspectedPlan: plan })
    } catch (err) {
      set({ errorText: presentRpcError(err) })
    } finally {
      if (get().inspectedItem?.mediaId === item.mediaId) set({ inspectingLoading: false })
      void pumpPrefetch()
    }
  },

  closeInspectorDrawer: () => set({ inspectedItem: null }),

  applyItemOverride: () => {
    const st = get()
    const item = st.inspectedItem
    const cfg = st.inspectedConfig
    if (!item || !cfg) return
    const nextPlanMap = st.inspectedPlan ? { ...st.itemPlanMap, [item.mediaId]: st.inspectedPlan } : st.itemPlanMap
    set({
      itemOverrides: { ...st.itemOverrides, [item.mediaId]: cloneConfig(cfg) },
      itemPlanMap: nextPlanMap,
    })
  },

  clearItemOverride: async (mediaId) => {
    const st = get()
    if (!st.itemOverrides[mediaId]) return
    const next = { ...st.itemOverrides }
    delete next[mediaId]
    set({ itemOverrides: next })
    const m = get().itemMediaMap[mediaId]
    if (m) {
      const plan = await resolveFor(m, get().batchConfig)
      if (plan) set({ itemPlanMap: { ...get().itemPlanMap, [mediaId]: plan } })
    }
    if (get().inspectedItem?.mediaId === mediaId && get().inspectedItem) {
      await get().inspectPlaylistItem(get().inspectedItem!, true)
    }
  },

  quickDownload: async () => {
    set({ errorText: null })
    const targets = await ensureParsed()
    const accepted = targets.filter((t) => t.accepted)
    if (accepted.length === 0) return null

    const tasksStore = useTasksStore.getState()
    const layer = configToLayer(get().presetConfig)

    if (accepted.length === 1) {
      const target = accepted[0]
      const isList =
        target.targetKind === 'yt_playlist' ||
        target.targetKind === 'yt_channel' ||
        target.targetKind === 'yt_custom_path' ||
        target.targetKind === 'yt_search'
      const policy = useAppStore.getState().settings?.defaultPreset.blindPlaylistExpand.policy ?? 'auto_within_threshold'
      if (isList && policy === 'always_inspect_list') {
        const isChannel = isChannelTarget(target)
        const kind: ListKind = isChannel ? 'channel' : 'playlist'
        const tab = normalizeChannelTab(target.channelTab)
        set({ activeTarget: target, channelTab: tab })
        const streamUrl = isChannel ? buildChannelTabUrl(target.normalizedUrl, tab) : target.normalizedUrl
        await startPlaylistStream(streamUrl, kind)
        return { kind: 'opened_list', count: 0 }
      }
      const created = await invokeCommand<EnqueueSingleRequest, TaskRecord>('tasks.enqueue_single', {
        target,
        media: null,
        presetOverride: layer,
        batchOverride: null,
        itemOverride: null,
      })
      tasksStore.upsertSingleTask(created)
      set({ rawInput: '', parsedTargets: [] })
      return { kind: 'single', count: 1 }
    }

    const res = await invokeCommand<EnqueueBatchRequest, EnqueueBatchResponse>('tasks.enqueue_batch', {
      items: accepted.map((target) => ({ target, media: null, itemOverride: null, summary: null })),
      batchOverride: layer,
    })
    for (const task of res.tasks) tasksStore.upsertSingleTask(task)
    set({ rawInput: '', parsedTargets: [] })
    return { kind: 'batch', count: res.tasks.length }
  },

  enqueueSingle: async () => {
    const st = get()
    if (!st.activeTarget) return false
    set({ errorText: null })
    const created = await invokeCommand<EnqueueSingleRequest, TaskRecord>('tasks.enqueue_single', {
      target: st.activeTarget,
      media: st.singleMedia,
      presetOverride: configToLayer(st.singleConfig),
      batchOverride: null,
      itemOverride: null,
    })
    useTasksStore.getState().upsertSingleTask(created)
    return true
  },

  enqueueSelectedListItems: async () => {
    const st = get()
    const selected = st.playlistItems.filter((item) => st.playlistSelectedIds.has(item.mediaId))
    if (selected.length === 0) return 0
    set({ errorText: null })
    const parseRes = await invokeCommand<ParseInputRequest, BatchParseResult>('url.parse', {
      rawInput: selected.map((s) => s.canonicalUrl).join('\n'),
    })
    const items = selected.map((summary, idx) => ({
      target: parseRes.targets[idx] ?? st.activeTarget!,
      media: st.itemMediaMap[summary.mediaId] ?? null,
      itemOverride: st.itemOverrides[summary.mediaId] ? configToLayer(st.itemOverrides[summary.mediaId]) : null,
      summary,
    }))
    const res = await invokeCommand<EnqueueBatchRequest, EnqueueBatchResponse>(
      'tasks.enqueue_batch',
      { items, batchOverride: configToLayer(st.batchConfig) },
      { timeoutMs: 120_000 },
    )
    useTasksStore.getState().upsertManyTasks(res.tasks)
    return res.tasks.length
  },

  startReparseFromTask: async (task) => {
    get().cancelPlaylistStream()
    set({
      reparseSourceTask: task,
      rawInput: task.url,
      isCompound: false,
      compoundScope: 'one',
    })
    useAppStore.getState().navigateTo('workbench')

    let seed = cloneConfig(toBaseline(get().presetConfig))
    try {
      const intent = JSON.parse(task.effectiveIntentJson) as EffectiveIntent
      seed = configFromIntent(intent)
    } catch {
      // fall back to preset defaults
    }
    await extractSingleTarget(task.url, seed, true)
  },

  reparseCurrentSingle: async () => {
    const st = get()
    const url = st.activeTarget?.normalizedUrl ?? st.singleMedia?.summary.canonicalUrl
    if (!url) return
    await extractSingleTarget(url, cloneConfig(toBaseline(st.singleConfig)), true)
  },

  reparseCurrentList: async () => {
    const st = get()
    if (st.listKind === 'batch') {
      await st.analyze()
      return
    }
    const target = st.activeTarget
    if (!target) return
    const baseUrl = st.isCompound && st.compoundScope === 'list' ? resolvePlaylistStreamUrl(target) : target.normalizedUrl
    const targetUrl = st.listKind === 'channel' ? buildChannelTabUrl(baseUrl, st.channelTab) : baseUrl
    cachedCompoundListComplete = false
    if (st.listKind === 'channel') {
      const { guest, profileId } = getEffectiveYtContext()
      const stale = st.listResolvedAsGuest !== null && (st.listResolvedAsGuest !== guest || (!guest && st.listResolvedProfileId !== profileId))
      if (stale) {
        channelTabCache.clear()
        currentChannelGroupKey = computeChannelGroupKey(target)
        await startPlaylistStream(targetUrl, 'channel', { preserveChannelContext: false, bypassCache: true })
        return
      }
      if (currentChannelGroupKey) channelTabCache.delete(`${currentChannelGroupKey}|${st.channelTab}`)
      await startPlaylistStream(targetUrl, 'channel', { preserveChannelContext: true, bypassCache: true })
      return
    }
    await startPlaylistStream(targetUrl, st.listKind, { preserveChannelContext: false, bypassCache: true })
  },

  exitGuestModeAndReparseSingle: async () => {
    const appStore = useAppStore.getState()
    if (appStore.settings?.temporaryAnonymousMode) {
      await appStore.saveSettings({ ...appStore.settings, temporaryAnonymousMode: false })
    }
    await get().reparseCurrentSingle()
  },

  exitGuestModeAndReinspectDrawer: async () => {
    const appStore = useAppStore.getState()
    if (appStore.settings?.temporaryAnonymousMode) {
      await appStore.saveSettings({ ...appStore.settings, temporaryAnonymousMode: false })
    }
    const item = get().inspectedItem
    if (!item) return
    const nextMap = { ...get().itemMediaMap }
    delete nextMap[item.mediaId]
    set({ itemMediaMap: nextMap })
    await get().inspectPlaylistItem(item, false, true)
  },

  clearReparseSource: () => set({ reparseSourceTask: null }),

  resetWorkspace: (clearInput = false) => {
    get().cancelPlaylistStream()
    cachedCompoundListUrl = null
    cachedCompoundListComplete = false
    channelTabCache.clear()
    currentChannelGroupKey = null
    visibleRange = [0, 7]
    cacheInsertOrder.length = 0
    set({
      mode: 'empty',
      errorText: null,
      activeTarget: null,
      singleMedia: null,
      singlePlan: null,
      isCompound: false,
      compoundScope: 'one',
      reparseSourceTask: null,
      listResolvedAsGuest: null,
      listResolvedProfileId: null,
      playlistTitle: null,
      playlistUploader: null,
      channelFallbackTitle: null,
      channelFallbackThumb: null,
      playlistItems: [],
      playlistSelectedIds: new Set(),
      playlistSearch: '',
      itemOverrides: {},
      itemMediaMap: {},
      itemPlanMap: {},
      inspectedItem: null,
      inspectedMedia: null,
      inspectedPlan: null,
      inspectedConfig: null,
      ...(clearInput ? { rawInput: '', parsedTargets: [] } : null),
    })
  },
}))

registerPresetDefaultsSync((nextDefaults, prevDefaults) => {
  useWorkbenchStore.getState().syncPresetFromDefaults(nextDefaults, prevDefaults)
})
