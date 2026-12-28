import { create } from 'zustand'
import type {
  ApplyOnlineYtDlpUpdateRequest,
  BatchParseResult,
  CheckToolUpdateRequest,
  EffectiveIntent,
  EnqueueSingleRequest,
  ParseInputRequest,
  TaskControlRequest,
  TaskControlResponse,
  TaskPageResult,
  TaskRecord,
  TaskStatusKind,
  ToolReleaseCheckResult,
  ToolStatusRecord,
} from '../contracts/generated'
import { invokeCommand, onHostPush } from '../services/hostBridge'
import { copyLinks } from '../services/ownClipboard'
import { configFromIntent, configToLayer } from '../domain/mediaConfig'
import { isOldClipTask, taskGroupOf, taskPrimaryArtifact, type TaskGroup } from '../presentation/tasks'
import { useAppStore } from './useAppStore'

export type TaskFilterGroup = 'all' | TaskGroup
export type BatchActionKind = 'start' | 'pause' | 'cancel' | 'retry' | 'copy' | 'folder' | 'remove' | 'removeFiles'

const TIER_LADDER = [2160, 1440, 1080, 720, 480, 360]

export function isTaskActiveStatus(t: TaskRecord): boolean {
  return (
    t.status === 'downloading' ||
    t.status === 'queued' ||
    t.status === 'extracting' ||
    t.status === 'postprocessing'
  )
}

export function computeTaskCounts(tasks: readonly TaskRecord[]) {
  let active = 0
  let completed = 0
  let attention = 0
  let anyRunning = false
  let anyResumable = false
  for (const t of tasks) {
    const g = taskGroupOf(t)
    if (g === 'active') active++
    else if (g === 'completed') completed++
    else if (g === 'attention') attention++
    if (isTaskActiveStatus(t)) anyRunning = true
    if (t.status === 'paused' || t.status === 'interrupted') anyResumable = true
  }
  return { all: tasks.length, active, completed, attention, anyRunning, anyResumable }
}

function pruneSelectionForTasks(
  nextTasks: readonly TaskRecord[],
  state: Pick<TasksState, 'selecting' | 'selectedIds' | 'expandedIds' | 'lastClickedId'>,
): Partial<TasksState> {
  const validIds = new Set(nextTasks.map((t) => t.id))
  const nextSelected = new Set<string>()
  for (const id of state.selectedIds) {
    if (validIds.has(id)) nextSelected.add(id)
  }
  const nextExpanded = new Set<string>()
  for (const id of state.expandedIds) {
    if (validIds.has(id)) nextExpanded.add(id)
  }
  const emptyList = nextTasks.length === 0
  return {
    selectedIds: emptyList ? new Set() : nextSelected,
    expandedIds: nextExpanded,
    lastClickedId: state.lastClickedId && validIds.has(state.lastClickedId) ? state.lastClickedId : null,
    selecting: emptyList ? false : state.selecting,
  }
}

export function filterTaskList(
  tasks: readonly TaskRecord[],
  group: TaskFilterGroup,
  query: string,
): TaskRecord[] {
  const q = query.trim().toLowerCase()
  return tasks.filter((t) => {
    if (group !== 'all' && taskGroupOf(t) !== group) return false
    if (!q) return true
    return (
      t.title.toLowerCase().includes(q) ||
      t.url.toLowerCase().includes(q) ||
      (t.videoId?.toLowerCase().includes(q) ?? false) ||
      (t.channelName?.toLowerCase().includes(q) ?? false)
    )
  })
}

let pushBound = false

export interface TasksState {
  tasks: TaskRecord[]
  filterGroup: TaskFilterGroup
  searchQuery: string

  expandedIds: Set<string>
  selecting: boolean
  selectedIds: Set<string>
  lastClickedId: string | null
  controllingIds: Set<string>

  pendingRemoveTask: TaskRecord | null
  removeDialogOpen: boolean

  setFilterGroup: (group: TaskFilterGroup) => void
  setSearchQuery: (q: string) => void
  setRemoveDialogOpen: (open: boolean) => void
  setInitialTasks: (list: readonly TaskRecord[]) => void
  upsertSingleTask: (updated: TaskRecord) => void
  upsertManyTasks: (incoming: readonly TaskRecord[]) => void
  bindPushHandlers: () => void
  refreshTasks: (statusFilter?: TaskStatusKind | null) => Promise<void>
  controlTask: (taskId: string, action: string, deleteFiles?: boolean) => Promise<TaskControlResponse>
  pauseOrResumeAll: () => Promise<void>
  retryLowerQuality: (task: TaskRecord) => Promise<void>
  executeFixAction: (task: TaskRecord, fixCode: string) => Promise<'retried' | 'navigated'>
  toggleExpanded: (taskId: string) => void
  toggleSelecting: () => void
  toggleTaskSelected: (taskId: string) => void
  handleRowSelectClick: (task: TaskRecord, shiftKey: boolean, ctrlOrMeta: boolean) => void
  toggleSelectAllFiltered: (filtered: readonly TaskRecord[]) => void
  runBatchAction: (kind: BatchActionKind) => Promise<{ done: number; skipped: number }>
  requestRemoveTask: (task: TaskRecord) => 'removed' | 'prompted'
  confirmRemoveTask: (deleteFiles: boolean, rememberChoice: boolean) => Promise<void>
  revealNewTasks: () => void
}

/** Newest first by creation, so progress updates never make running rows trade places. */
function inStableOrder(list: readonly TaskRecord[]): TaskRecord[] {
  return [...list].sort((a, b) => b.createdAtMs - a.createdAtMs || (a.id < b.id ? 1 : -1))
}

export const useTasksStore = create<TasksState>((set, get) => ({
  tasks: [],
  filterGroup: 'all',
  searchQuery: '',

  expandedIds: new Set(),
  selecting: false,
  selectedIds: new Set(),
  lastClickedId: null,
  controllingIds: new Set(),

  pendingRemoveTask: null,
  removeDialogOpen: false,

  setFilterGroup: (filterGroup) => set({ filterGroup }),
  setSearchQuery: (searchQuery) => set({ searchQuery }),
  setRemoveDialogOpen: (removeDialogOpen) =>
    set(removeDialogOpen ? { removeDialogOpen } : { removeDialogOpen, pendingRemoveTask: null }),

  setInitialTasks: (list) => {
    const nextTasks = inStableOrder(list)
    set({
      tasks: nextTasks,
      ...pruneSelectionForTasks(nextTasks, get()),
    })
  },

  upsertSingleTask: (updated) => {
    const list = [...get().tasks]
    const idx = list.findIndex((t) => t.id === updated.id)
    if (idx >= 0) {
      list[idx] = updated
      set({ tasks: list })
      return
    }
    set({ tasks: inStableOrder([updated, ...list]) })
  },

  upsertManyTasks: (incoming) => {
    if (incoming.length === 0) return
    const map = new Map<string, TaskRecord>()
    for (const t of get().tasks) map.set(t.id, t)
    for (const t of incoming) map.set(t.id, t)
    set({ tasks: inStableOrder([...map.values()]) })
  },

  bindPushHandlers: () => {
    if (pushBound) return
    pushBound = true

    onHostPush<TaskRecord>('task.updated', (task) => {
      get().upsertSingleTask(task)
    })

    onHostPush<TaskPageResult>('tasks.reloaded', (page) => {
      get().setInitialTasks(page.items)
    })
  },

  refreshTasks: async (statusFilter = null) => {
    const page = await invokeCommand<unknown, TaskPageResult>('tasks.query', {
      statusFilter,
      searchQuery: null,
      limit: 500,
    })
    get().setInitialTasks(page.items)
  },

  controlTask: async (taskId, action, deleteFiles = false) => {
    if (get().controllingIds.has(taskId)) {
      return { accepted: false, updatedTask: null, deletedFiles: 0, errorMessage: null }
    }
    const next = new Set(get().controllingIds)
    next.add(taskId)
    set({ controllingIds: next })
    try {
      const res = await invokeCommand<TaskControlRequest, TaskControlResponse>('tasks.control', {
        taskId,
        action,
        deleteFiles,
      })
      if (res.updatedTask) {
        get().upsertSingleTask(res.updatedTask)
      } else if (action === 'remove' && res.accepted) {
        const nextTasks = get().tasks.filter((t) => t.id !== taskId)
        set({
          tasks: nextTasks,
          ...pruneSelectionForTasks(nextTasks, get()),
        })
      }
      return res
    } finally {
      const cleaned = new Set(get().controllingIds)
      cleaned.delete(taskId)
      set({ controllingIds: cleaned })
    }
  },

  pauseOrResumeAll: async () => {
    const { tasks, controlTask } = get()
    const running = tasks.some(isTaskActiveStatus)
    const targets = running
      ? tasks
          .filter(isTaskActiveStatus)
          .sort((a, b) => (a.status === 'queued' ? 0 : 1) - (b.status === 'queued' ? 0 : 1))
      : tasks.filter((t) => t.status === 'paused' || t.status === 'interrupted')
    for (const t of targets) {
      await controlTask(t.id, running ? 'pause' : 'resume')
    }
  },

  retryLowerQuality: async (task) => {
    if (isOldClipTask(task)) {
      // This would make a new task for the whole video; the backend refuses a retry and says why.
      await get().controlTask(task.id, 'retry')
      return
    }
    const parseRes = await invokeCommand<ParseInputRequest, BatchParseResult>('url.parse', { rawInput: task.url })
    const target = parseRes.targets.find((x) => x.accepted)
    if (!target) {
      await get().controlTask(task.id, 'retry')
      return
    }

    let baseCfg = null
    try {
      const intent = JSON.parse(task.effectiveIntentJson) as EffectiveIntent
      baseCfg = configFromIntent(intent)
    } catch {
      baseCfg = null
    }

    let nextTier = 720
    if (baseCfg) {
      const curTier = baseCfg.tier === 'best' ? 2160 : baseCfg.tier
      const hit = TIER_LADDER.find((tier) => tier < curTier)
      nextTier = hit ?? 360
      baseCfg.tier = (nextTier >= 480 ? nextTier : 480) as 2160 | 1440 | 1080 | 720 | 480
    }

    const layer = baseCfg
      ? configToLayer(baseCfg)
      : {
          ...configToLayer(configFromIntent(JSON.parse(task.effectiveIntentJson) as EffectiveIntent)),
          video: { state: 'auto' as const, maxNominalTier: nextTier, preferredCodec: null, preferHdr: false },
        }

    await get().controlTask(task.id, 'remove', false)
    const created = await invokeCommand<EnqueueSingleRequest, TaskRecord>('tasks.enqueue_single', {
      target,
      media: null,
      presetOverride: null,
      batchOverride: null,
      itemOverride: layer,
    })
    get().upsertSingleTask(created)
  },

  executeFixAction: async (task, fixCode) => {
    const appStore = useAppStore.getState()
    switch (fixCode) {
      case 'extract_cookie':
        appStore.navigateTo('settings', 'account')
        return 'navigated'
      case 'exit_guest_mode': {
        if (appStore.settings?.temporaryAnonymousMode) {
          await appStore.saveSettings({ ...appStore.settings, temporaryAnonymousMode: false })
        }
        await get().controlTask(task.id, 'retry')
        return 'retried'
      }
      case 'switch_proxy':
        appStore.navigateTo('settings', 'network')
        return 'navigated'
      case 'change_download_dir':
        appStore.navigateTo('settings', 'download')
        return 'navigated'
      case 'enable_pot_provider':
      case 'refresh_pot':
      case 'install_js_runtime':
        appStore.navigateTo('settings', 'components')
        return 'navigated'
      case 'update_component': {
        try {
          const channel = (JSON.parse(task.effectiveIntentJson) as EffectiveIntent).ytDlpCore ?? 'stable'
          const check = await invokeCommand<CheckToolUpdateRequest, ToolReleaseCheckResult>('toolchain.check_ytdlp', {
            channel,
            forceRefresh: false,
            toolKind: 'yt_dlp',
          })
          await invokeCommand<ApplyOnlineYtDlpUpdateRequest, ToolStatusRecord>(
            'toolchain.update_ytdlp_online',
            {
              channel,
              downloadUrl: check.downloadUrl,
              toolKind: 'yt_dlp',
              expectedSha256: check.expectedSha256 ?? null,
            },
            { timeoutMs: 120_000 },
          )
          await appStore.refreshTools()
          await get().controlTask(task.id, 'retry')
          return 'retried'
        } catch {
          appStore.navigateTo('settings', 'components')
          return 'navigated'
        }
      }
      default:
        appStore.navigateTo('settings', 'components')
        return 'navigated'
    }
  },

  toggleExpanded: (taskId) => {
    const next = new Set(get().expandedIds)
    if (next.has(taskId)) next.delete(taskId)
    else next.add(taskId)
    set({ expandedIds: next })
  },

  toggleSelecting: () => {
    const nextSelecting = !get().selecting
    if (!nextSelecting) {
      set({ selecting: false, selectedIds: new Set(), lastClickedId: null })
    } else {
      set({ selecting: true })
    }
  },

  toggleTaskSelected: (taskId) => {
    const next = new Set(get().selectedIds)
    if (next.has(taskId)) next.delete(taskId)
    else next.add(taskId)
    set({ selectedIds: next, lastClickedId: taskId })
  },

  handleRowSelectClick: (task, shiftKey, ctrlOrMeta) => {
    const st = get()
    if (shiftKey && st.lastClickedId) {
      const list = filterTaskList(st.tasks, st.filterGroup, st.searchQuery)
      const a = list.findIndex((t) => t.id === st.lastClickedId)
      const b = list.findIndex((t) => t.id === task.id)
      if (a >= 0 && b >= 0) {
        const [start, end] = a < b ? [a, b] : [b, a]
        const next = new Set(st.selectedIds)
        for (let i = start; i <= end; i++) next.add(list[i].id)
        set({ selecting: true, selectedIds: next })
        return
      }
    }
    if (ctrlOrMeta) {
      set({ selecting: true })
      get().toggleTaskSelected(task.id)
      return
    }
    if (st.selecting) {
      get().toggleTaskSelected(task.id)
    }
  },

  toggleSelectAllFiltered: (filtered) => {
    const next = new Set(get().selectedIds)
    const allSel = filtered.length > 0 && filtered.every((t) => next.has(t.id))
    for (const t of filtered) {
      if (allSel) next.delete(t.id)
      else next.add(t.id)
    }
    set({ selectedIds: next })
  },

  runBatchAction: async (kind) => {
    const { tasks, selectedIds, controlTask } = get()
    const chosen = tasks.filter((t) => selectedIds.has(t.id))
    if (chosen.length === 0) return { done: 0, skipped: 0 }

    if (kind === 'copy') {
      await copyLinks(chosen.map((t) => t.url).join('\n'))
      return { done: chosen.length, skipped: 0 }
    }

    if (kind === 'folder') {
      const target = chosen.find((t) => taskPrimaryArtifact(t)?.existsOnDisk) ?? chosen[0]
      await controlTask(target.id, 'open_folder')
      return { done: 1, skipped: chosen.length - 1 }
    }

    if (kind === 'remove' || kind === 'removeFiles') {
      const delFiles = kind === 'removeFiles'
      for (const t of chosen) {
        await controlTask(t.id, 'remove', delFiles)
      }
      const nextTasks = get().tasks
      set({
        selectedIds: new Set(),
        lastClickedId: null,
        selecting: nextTasks.length === 0 ? false : get().selecting,
      })
      return { done: chosen.length, skipped: 0 }
    }

    let done = 0
    let skipped = 0
    const ordered =
      kind === 'pause' || kind === 'cancel'
        ? [...chosen].sort((a, b) => (a.status === 'queued' ? 0 : 1) - (b.status === 'queued' ? 0 : 1))
        : chosen
    for (const t of ordered) {
      if (kind === 'start' && (t.status === 'paused' || t.status === 'interrupted')) {
        const res = await controlTask(t.id, 'resume')
        if (res.accepted) done += 1
        else skipped += 1
      } else if (kind === 'pause' && isTaskActiveStatus(t)) {
        const res = await controlTask(t.id, 'pause')
        if (res.accepted) done += 1
        else skipped += 1
      } else if (
        kind === 'cancel' &&
        (isTaskActiveStatus(t) || t.status === 'paused' || t.status === 'interrupted' || t.status === 'attention_needed')
      ) {
        const res = await controlTask(t.id, 'cancel')
        if (res.accepted) done += 1
        else skipped += 1
      } else if (
        kind === 'retry' &&
        (t.status === 'failed' || t.status === 'attention_needed' || t.status === 'completed' || t.status === 'cancelled')
      ) {
        const res = await controlTask(t.id, 'retry')
        if (res.accepted) done += 1
        else skipped += 1
      } else {
        skipped += 1
      }
    }
    return { done, skipped }
  },

  requestRemoveTask: (task) => {
    const policy = useAppStore.getState().settings?.taskDeletionPolicy ?? 'always_ask'
    if (policy !== 'always_ask') {
      void get().controlTask(task.id, 'remove', policy === 'delete_files')
      return 'removed'
    }
    set({ pendingRemoveTask: task, removeDialogOpen: true })
    return 'prompted'
  },

  confirmRemoveTask: async (deleteFiles, rememberChoice) => {
    const task = get().pendingRemoveTask
    set({ removeDialogOpen: false, pendingRemoveTask: null })
    if (!task) return

    const appStore = useAppStore.getState()
    if (rememberChoice && appStore.settings) {
      await appStore.saveSettings({
        ...appStore.settings,
        taskDeletionPolicy: deleteFiles ? 'delete_files' : 'keep_files',
      })
    }
    await get().controlTask(task.id, 'remove', deleteFiles)
  },

  revealNewTasks: () => {
    const st = get()
    const updates: Partial<TasksState> = {}
    if (st.filterGroup === 'completed' || st.filterGroup === 'attention') {
      updates.filterGroup = 'all'
    }
    if (st.searchQuery) {
      updates.searchQuery = ''
    }
    if (Object.keys(updates).length > 0) set(updates)
  },
}))
