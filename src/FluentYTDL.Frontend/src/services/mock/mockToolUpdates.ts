// Plays component checks and updates for the preview without a host.
import {
  TOOL_UPDATES_PUSH_TOPIC,
  type CheckToolUpdatesRequest,
  type StartToolUpdatesRequest,
  type ToolReleaseCheckResult,
  type ToolStatusRecord,
  type ToolUpdatePhase,
  type ToolUpdatesSnapshot,
  type ToolUpdateState,
  type ToolUpdateTarget,
} from '../../contracts/generated'

interface Tools {
  get: () => ToolStatusRecord[]
  set: (tools: ToolStatusRecord[]) => void
  push: (topic: string, data: unknown) => void
}

const MB = 1_000_000
const LATEST: Record<string, { version: string; tag?: string; size: number; optional?: boolean }> = {
  'yt_dlp:stable': { version: '2026.12.12', size: 18 * MB },
  'yt_dlp:nightly': { version: '2026.12.27.232958', size: 18 * MB },
  'yt_dlp:master': { version: '2026.12.28.101512', size: 18 * MB },
  'yt_dlp:sabr': { version: '2026.12.13', tag: 'sabr-3f9c1d20ab47-90be11c2d4e5', size: 22 * MB },
  ffmpeg: { version: 'N-131086-gad382e70c0-20261229', tag: 'autobuild-2026-12-29-14-10', size: 208 * MB, optional: true },
  deno: { version: '2.9.7', size: 45 * MB },
  pot_provider: { version: '2.0.3', size: 3 * MB },
  atomic_parsley: { version: '20240608.083822.0 1ed9031', size: MB },
}

const keyOf = (t: ToolUpdateTarget) => (t.ytDlpCore ? `${t.kind}:${t.ytDlpCore}` : t.kind)
const idle = (target: ToolUpdateTarget): ToolUpdateState => ({
  target, phase: 'idle', step: 0, stepCount: 0, downloadedBytes: 0, totalBytes: null, speedBytesPerSec: null, canCancel: false,
  release: null, errorCode: null, errorParameters: null,
})

export function createMockToolUpdates(tools: Tools) {
  const states = new Map<string, ToolUpdateState>()
  const timers = new Map<string, number>()
  const waiters: (() => void)[] = []
  let checking = false
  for (const core of ['stable', 'nightly', 'master', 'sabr'] as const) states.set(`yt_dlp:${core}`, idle({ kind: 'yt_dlp', ytDlpCore: core }))
  for (const kind of ['ffmpeg', 'deno', 'pot_provider', 'atomic_parsley'] as const) states.set(kind, idle({ kind, ytDlpCore: null }))

  const toolOf = (t: ToolUpdateTarget) => tools.get().find((x) => x.kind === t.kind && x.ytDlpCore === t.ytDlpCore)
  const canUpdate = (s: ToolUpdateState) => s.release?.verdict === 'update' && (s.phase === 'idle' || s.phase === 'failed')

  function snapshot(): ToolUpdatesSnapshot {
    const items = [...states.values()]
    return { checking, checkedAtUtc: items.find((i) => i.release)?.release?.checkedAtUtc ?? null, updateCount: items.filter(canUpdate).length, items }
  }

  function change(key: string, next: Partial<ToolUpdateState>) {
    states.set(key, { ...states.get(key)!, ...next })
    tools.push(TOOL_UPDATES_PUSH_TOPIC, snapshot())
  }

  function release(target: ToolUpdateTarget): ToolReleaseCheckResult | null {
    const tool = toolOf(target)
    if (!tool?.exists) return null
    const latest = LATEST[keyOf(target)]
    const same = tool.version === latest.version
    return {
      kind: target.kind, channel: target.ytDlpCore ?? 'stable', currentVersion: tool.version, latestVersion: latest.version,
      updateAvailable: !same && !latest.optional, downloadUrl: 'https://example.invalid/tool.zip', releaseNotesUrl: 'https://example.invalid/notes',
      rateLimited: false, rateLimitResetSeconds: null, fromCache: false, checkedAtUtc: new Date().toISOString(), latestIncompatible: false,
      statusCode: null, expectedSha256: null, verdict: same ? 'up_to_date' : latest.optional ? 'optional_update' : 'update',
      latestReleaseTag: latest.tag ?? latest.version, latestPublishedAtUtc: '2026-12-13T02:00:00Z',
    }
  }

  function finish(key: string, next: Partial<ToolUpdateState>) {
    window.clearInterval(timers.get(key))
    timers.delete(key)
    const { target, release: known } = states.get(key)!
    change(key, { ...idle(target), release: known, ...next })
    if (timers.size === 0) waiters.splice(0).forEach((done) => done())
  }

  function start(target: ToolUpdateTarget) {
    const key = keyOf(target)
    if (timers.has(key)) return
    const total = LATEST[key].size
    const steps: ToolUpdatePhase[] = target.kind === 'pot_provider' ? ['verifying', 'preparing', 'installing'] : ['verifying', 'installing']
    const speed = Math.max(8 * MB, total / 8)
    let bytes = 0
    change(key, { ...idle(target), release: states.get(key)!.release, phase: 'downloading', step: 1, stepCount: steps.length + 1, totalBytes: total, canCancel: true })
    timers.set(key, window.setInterval(() => {
      bytes += speed / 4
      if (bytes < total) return change(key, { downloadedBytes: bytes, speedBytesPerSec: speed })
      const step = Math.floor((bytes - total) / speed)
      if (step < steps.length) return change(key, { phase: steps[step], step: step + 2, canCancel: steps[step] !== 'installing' })
      const latest = LATEST[key]
      tools.set(tools.get().map((x) => (x.kind === target.kind && x.ytDlpCore === target.ytDlpCore
        ? { ...x, exists: true, compatible: true, version: latest.version, releaseTag: latest.tag ?? latest.version, channel: target.ytDlpCore }
        : x)))
      tools.push('toolchain.updated', tools.get())
      finish(key, { release: release(target) })
    }, 250))
  }

  return {
    async check(_req: CheckToolUpdatesRequest): Promise<ToolUpdatesSnapshot> {
      checking = true
      tools.push(TOOL_UPDATES_PUSH_TOPIC, snapshot())
      await new Promise((r) => window.setTimeout(r, 500))
      checking = false
      for (const [key, s] of states) states.set(key, { ...s, release: release(s.target) })
      tools.push(TOOL_UPDATES_PUSH_TOPIC, snapshot())
      return snapshot()
    },
    async start(req: StartToolUpdatesRequest): Promise<ToolUpdatesSnapshot> {
      for (const target of req.targets.length ? req.targets : [...states.values()].filter(canUpdate).map((s) => s.target)) start(target)
      if (req.wait && timers.size > 0) await new Promise<void>((done) => waiters.push(done))
      return snapshot()
    },
    cancel(target: ToolUpdateTarget): ToolUpdatesSnapshot {
      if (timers.has(keyOf(target))) finish(keyOf(target), {})
      return snapshot()
    },
  }
}
