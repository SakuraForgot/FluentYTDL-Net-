import type {
  DroppedFileResponse,
  HostPushEnvelope,
  IpcRequestEnvelope,
  IpcResponseEnvelope,
  PageDimPayload,
  TitlebarSlotRect,
} from '../contracts/generated'
import { cancelMockRequest, invokeMockCommand, registerMockPushSink } from './mock/mockHost'

type WebViewBridge = {
  postMessage: (msg: unknown) => void
  postMessageWithAdditionalObjects?: (msg: unknown, objects: ArrayLike<unknown>) => void
  addEventListener: (event: 'message', listener: (ev: MessageEvent) => void) => void
  removeEventListener: (event: 'message', listener: (ev: MessageEvent) => void) => void
}

declare global {
  interface Window {
    chrome?: {
      webview?: WebViewBridge
    }
  }
}

export class HostRpcError extends Error {
  readonly code: string
  readonly parameters: Readonly<Record<string, string>> | null

  constructor(code: string, parameters: Readonly<Record<string, string>> | null = null) {
    const detail = parameters?.message ? `${code}: ${parameters.message}` : code
    super(detail)
    this.name = 'HostRpcError'
    this.code = code
    this.parameters = parameters
  }
}

interface PendingRpc {
  resolve: (data: unknown) => void
  reject: (err: Error) => void
  timer: number | null
}

type PushHandler = (data: unknown, seq: number) => void

const pendingRequests = new Map<string, PendingRpc>()
const pushListeners = new Map<string, Set<PushHandler>>()
let requestCounter = 0
let initialized = false
let mockSeq = 0

function getWebView(): WebViewBridge | null {
  return typeof window !== 'undefined' ? (window.chrome?.webview ?? null) : null
}

function postWireMessage(wv: WebViewBridge, type: string, payload: unknown, files?: readonly File[]): void {
  const message = JSON.stringify({ type, payload })
  if (files && wv.postMessageWithAdditionalObjects) wv.postMessageWithAdditionalObjects(message, files)
  else wv.postMessage(message)
}

export function isWebViewHost(): boolean {
  return getWebView() !== null
}

export function isMockHost(): boolean {
  if (isWebViewHost()) return false
  if (import.meta.env.VITE_MOCK_HOST === '0') return false
  return true
}

function handleIncomingWireMessage(ev: MessageEvent): void {
  let msg = ev.data as { type?: string; payload?: unknown } | string
  if (typeof msg === 'string') {
    try {
      msg = JSON.parse(msg) as { type?: string; payload?: unknown }
    } catch {
      return
    }
  }

  if (!msg || typeof msg !== 'object') {
    return
  }

  if (msg.type === 'ipc:response' && msg.payload) {
    const resp = msg.payload as IpcResponseEnvelope
    const pending = pendingRequests.get(resp.requestId)
    if (!pending) {
      return
    }

    pendingRequests.delete(resp.requestId)
    if (pending.timer !== null) {
      window.clearTimeout(pending.timer)
    }

    if (resp.ok) {
      pending.resolve(resp.data)
    } else {
      pending.reject(new HostRpcError(resp.errorCode ?? 'ipc_error', resp.errorParameters ?? null))
    }
    return
  }

  if (msg.type === 'ipc:push' && msg.payload) {
    const push = msg.payload as HostPushEnvelope
    dispatchPush(push.topic, push.data, push.seq)
    return
  }

  if (msg.type && msg.payload !== undefined) {
    dispatchPush(msg.type, msg.payload, 0)
  }
}

function dispatchPush(topic: string, data: unknown, seq: number): void {
  const handlers = pushListeners.get(topic)
  if (!handlers) {
    return
  }

  for (const fn of handlers) {
    try {
      fn(data, seq)
    } catch (err) {
      console.error(`Host push handler error [${topic}]:`, err)
    }
  }
}

export function ensureHostBridgeInitialized(): void {
  if (initialized) {
    return
  }

  initialized = true
  const wv = getWebView()
  if (wv) {
    wv.addEventListener('message', handleIncomingWireMessage)
  } else if (isMockHost()) {
    registerMockPushSink((topic, data) => {
      mockSeq += 1
      dispatchPush(topic, data, mockSeq)
    })
  }
}

export function onHostPush<T = unknown>(topic: string, handler: (payload: T, seq: number) => void): () => void {
  ensureHostBridgeInitialized()
  let set = pushListeners.get(topic)
  if (!set) {
    set = new Set()
    pushListeners.set(topic, set)
  }

  const wrapped: PushHandler = (data, seq) => handler(data as T, seq)
  set.add(wrapped)
  return () => {
    set?.delete(wrapped)
  }
}

export function invokeCommandWithHandle<TReq = unknown, TRes = unknown>(
  command: string,
  payload?: TReq,
  options?: { timeoutMs?: number; workspaceId?: string; idempotencyKey?: string; files?: readonly File[] },
): { requestId: string; promise: Promise<TRes> } {
  ensureHostBridgeInitialized()
  requestCounter += 1
  const requestId = `req_${Date.now().toString(36)}_${requestCounter}`

  if (isMockHost()) {
    return {
      requestId,
      promise: invokeMockCommand<TRes>(command, payload, requestId),
    }
  }

  const wv = getWebView()
  if (!wv) {
    return {
      requestId,
      promise: Promise.reject(new HostRpcError('webview_host_unavailable')),
    }
  }

  const promise = new Promise<TRes>((resolve, reject) => {
    const timeoutMs = options?.timeoutMs ?? 60_000
    const timer = timeoutMs > 0
      ? window.setTimeout(() => {
          pendingRequests.delete(requestId)
          reject(new HostRpcError('ipc_timeout', { command }))
        }, timeoutMs)
      : null

    pendingRequests.set(requestId, {
      resolve: (data) => resolve(data as TRes),
      reject,
      timer,
    })

    const envelope: IpcRequestEnvelope = {
      requestId,
      command,
      idempotencyKey: options?.idempotencyKey ?? null,
      workspaceId: options?.workspaceId ?? null,
      payload: payload ?? null,
    }

    postWireMessage(wv, 'ipc:request', envelope, options?.files)
  })

  return { requestId, promise }
}

export function invokeCommand<TReq = unknown, TRes = unknown>(
  command: string,
  payload?: TReq,
  options?: { timeoutMs?: number; workspaceId?: string; idempotencyKey?: string; files?: readonly File[] },
): Promise<TRes> {
  return invokeCommandWithHandle<TReq, TRes>(command, payload, options).promise
}

/** Where a file dropped on the page is stored; the page itself only sees its name. */
export async function droppedFilePath(file: File): Promise<string | null> {
  const res = await invokeCommand<undefined, DroppedFileResponse>('window.dropped_file', undefined, { files: [file] })
  return res.path
}

export function cancelRequest(requestId: string): void {
  if (isMockHost()) {
    cancelMockRequest(requestId)
    return
  }

  const wv = getWebView()
  if (!wv) {
    return
  }

  postWireMessage(wv, 'ipc:cancel', { cancelRequestId: requestId })
}

/** The page starts to fade over to another theme or skin: the host fades what it paints in step. */
export function sendAppearanceFade(): void {
  const wv = getWebView()
  if (wv) postWireMessage(wv, 'chrome:appearanceFade', {})
}

export function sendChromeReady(): void {
  const wv = getWebView()
  if (wv) {
    postWireMessage(wv, 'chrome:ready', null)
  }
}

export function sendTitlebarRects(dpr: number, captionSlot: TitlebarSlotRect): void {
  const wv = getWebView()
  if (wv) {
    postWireMessage(wv, 'chrome:titlebarRects', { dpr, captionSlot })
  }
}

const pageDims: number[] = []

/**
 * Tells the host how far a modal darkens the page. The host paints the caption buttons itself and darkens
 * them alike. Returns the undo.
 */
export function dimHostChrome(amount: number): () => void {
  const send = () => {
    const wv = getWebView()
    const payload: PageDimPayload = { amount: Math.max(0, ...pageDims) }
    if (wv) postWireMessage(wv, 'chrome:pageDim', payload)
  }
  pageDims.push(amount)
  send()
  return () => {
    pageDims.splice(pageDims.indexOf(amount), 1)
    send()
  }
}

export function sendWindowAction(action: 'minimize' | 'toggleMaximize' | 'close'): void {
  const wv = getWebView()
  if (wv) {
    postWireMessage(wv, 'chrome:windowAction', { action })
  }
}
