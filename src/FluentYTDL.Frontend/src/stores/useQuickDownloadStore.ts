// "Download with preset" for every entry point: the button, pasting, and the clipboard monitor.
import { create } from 'zustand'
import { showToast } from '@/components/facade'
import type {
  BatchParseResult,
  EnqueueBatchItem,
  EnqueueBatchRequest,
  EnqueueBatchResponse,
  EnqueueSingleRequest,
  ParseInputRequest,
  TaskRecord,
} from '@/contracts/generated'
import { configToLayer, deliverToMode } from '@/domain/mediaConfig'
import { t } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { invokeCommand } from '@/services/hostBridge'
import { expandForDownload } from '@/services/listExpand'
import { useAppStore } from './useAppStore'
import { useTasksStore } from './useTasksStore'
import { startBatchList, useWorkbenchStore } from './useWorkbenchStore'

/** 'button' is an explicit click. The other two start by themselves and leave the user on the current page. */
export type QuickDownloadSource = 'button' | 'paste' | 'clipboard'

export interface LargeListPrompt {
  id: number
  text: string
  source: QuickDownloadSource
  severalLinks: boolean
  items: readonly EnqueueBatchItem[]
  truncated: boolean
  maxItems: number
  skippedCount: number
}

interface QuickDownloadState {
  busy: boolean
  /** Reading takes long enough to be worth telling the user. */
  reading: boolean
  prompts: readonly LargeListPrompt[]
  run: (text: string, source: QuickDownloadSource) => Promise<void>
  downloadAll: (prompt: LargeListPrompt) => Promise<void>
  openForPicking: (prompt: LargeListPrompt) => void
  dismiss: (id: number) => void
}

// The clipboard monitor and a paste can report the same link; a second Ctrl+V can repeat it.
const REPEAT_WINDOW_MS = 60_000
let lastAutomatic: { text: string; atMs: number } | null = null

let promptSeq = 0
let running = 0
let queue: Promise<void> = Promise.resolve()

const normalize = (text: string) => text.replace(/\r\n?/g, '\n').trim()

/** Takes the handled text out of the input box and keeps anything else the user has there. */
function clearInput(text: string): void {
  const { rawInput, setRawInput } = useWorkbenchStore.getState()
  if (rawInput.includes(text)) setRawInput(rawInput.replace(text, () => '').trim())
}

async function enqueue(items: readonly EnqueueBatchItem[]): Promise<number> {
  const layer = configToLayer(useWorkbenchStore.getState().presetConfig)
  const tasksStore = useTasksStore.getState()
  if (items.length === 1 && !items[0].summary) {
    const created = await invokeCommand<EnqueueSingleRequest, TaskRecord>('tasks.enqueue_single', {
      target: items[0].target,
      media: null,
      presetOverride: layer,
      batchOverride: null,
      itemOverride: null,
    })
    tasksStore.upsertSingleTask(created)
    return 1
  }
  const res = await invokeCommand<EnqueueBatchRequest, EnqueueBatchResponse>(
    'tasks.enqueue_batch',
    { items, batchOverride: layer },
    { timeoutMs: 120_000 },
  )
  tasksStore.upsertManyTasks(res.tasks)
  return res.tasks.length
}

async function enqueueAndReport(
  text: string,
  source: QuickDownloadSource,
  items: readonly EnqueueBatchItem[],
  { truncated, maxItems, skippedCount }: { truncated: boolean; maxItems: number; skippedCount: number },
): Promise<void> {
  const count = await enqueue(items)
  clearInput(text)
  if (source !== 'button') {
    lastAutomatic = { text, atMs: Date.now() }
  } else {
    useTasksStore.getState().revealNewTasks()
    useAppStore.getState().navigateTo('tasks')
  }
  const added = count === 1 ? t('workbench.enqueuedPresetSingleToast') : t('workbench.enqueuedPresetBatchToast', { count })
  const notes = [
    added,
    skippedCount > 0 ? t('workbench.knownSkipped', { count: skippedCount }) : null,
    truncated ? t('workbench.listTruncated', { max: maxItems }) : null,
  ]
  showToast(notes.filter(Boolean).join(' '), truncated ? 'caution' : 'success')
}

async function process(text: string, source: QuickDownloadSource): Promise<void> {
  const parsed = await invokeCommand<ParseInputRequest, BatchParseResult>('url.parse', { rawInput: text })
  const accepted = parsed.targets.filter((x) => x.accepted)
  // The input box already explains what is wrong with links it cannot use.
  if (accepted.length === 0) return

  if (source !== 'button' && lastAutomatic?.text === text && Date.now() - lastAutomatic.atMs < REPEAT_WINDOW_MS) {
    showToast(t('workbench.autoRepeatToast'), 'info')
    return
  }

  const res = await expandForDownload(accepted, deliverToMode(useWorkbenchStore.getState().presetConfig.deliver))
  if (res.decision === 'pick') {
    openPicker(text, accepted.length > 1 ? res.items : null)
    return
  }
  if (res.items.length === 0) {
    showToast(res.skippedCount > 0 ? t('workbench.allKnownToast', { count: res.skippedCount }) : t('workbench.listEmptyToast'), 'info')
    return
  }
  if (res.decision === 'confirm') {
    const prompt: LargeListPrompt = {
      id: ++promptSeq,
      text,
      source,
      severalLinks: accepted.length > 1,
      items: res.items,
      truncated: res.truncated,
      maxItems: res.maxItems,
      skippedCount: res.skippedCount,
    }
    useQuickDownloadStore.setState((s) => ({ prompts: [...s.prompts.filter((p) => p.text !== text), prompt] }))
    return
  }
  await enqueueAndReport(text, source, res.items, res)
}

/** One link opens its own list page; several links open as one combined list. */
function openPicker(text: string, items: readonly EnqueueBatchItem[] | null): void {
  const workbench = useWorkbenchStore.getState()
  workbench.setRawInput(text)
  useAppStore.getState().navigateTo('workbench')
  if (items) startBatchList(items)
  else void workbench.analyze()
}

function track(work: () => Promise<void>): Promise<void> {
  running += 1
  useQuickDownloadStore.setState({ busy: true })
  const readingTimer = window.setTimeout(() => useQuickDownloadStore.setState({ reading: true }), 500)
  return work()
    .catch((err: unknown) => showToast(presentRpcError(err), 'critical'))
    .finally(() => {
      window.clearTimeout(readingTimer)
      running -= 1
      if (running === 0) useQuickDownloadStore.setState({ busy: false, reading: false })
    })
}

export const useQuickDownloadStore = create<QuickDownloadState>((_set, get) => ({
  busy: false,
  reading: false,
  prompts: [],

  // One at a time, so links copied in quick succession are all handled, in order.
  run: (rawText, source) => {
    const text = normalize(rawText)
    if (!text) return Promise.resolve()
    queue = queue.then(() => track(() => process(text, source)))
    return queue
  },

  downloadAll: async (prompt) => {
    if (!get().prompts.some((p) => p.id === prompt.id)) return
    get().dismiss(prompt.id)
    await track(async () => {
      try {
        await enqueueAndReport(prompt.text, prompt.source, prompt.items, prompt)
      } catch (err) {
        useQuickDownloadStore.setState((s) => ({ prompts: [prompt, ...s.prompts] }))
        throw err
      }
    })
  },

  openForPicking: (prompt) => {
    get().dismiss(prompt.id)
    openPicker(prompt.text, prompt.severalLinks ? prompt.items : null)
  },

  dismiss: (id) => useQuickDownloadStore.setState((s) => ({ prompts: s.prompts.filter((p) => p.id !== id) })),
}))
