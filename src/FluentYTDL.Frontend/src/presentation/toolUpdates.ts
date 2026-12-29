// How a component, its version and a running update read on the settings page.
import type { PotDiagnosticStatus, ToolStatusRecord, ToolUpdatePhase, ToolUpdateState, ToolUpdateTarget } from '@/contracts/generated'
import { t } from '@/i18n'
import { HostRpcError } from '@/services/hostBridge'
import { presentRpcError, presentToolchainStatus } from './diagnostics'
import { enumLabel } from './enums'
import { formatBytes, formatDate, formatSpeed } from './format'

const RUNNING: ReadonlySet<ToolUpdatePhase> = new Set<ToolUpdatePhase>(['queued', 'downloading', 'verifying', 'preparing', 'installing'])

export const toolKey = (target: ToolUpdateTarget): string => (target.ytDlpCore ? `${target.kind}:${target.ytDlpCore}` : target.kind)

export const isUpdating = (state: ToolUpdateState): boolean => RUNNING.has(state.phase)

export const waitsForTasks = (state: ToolUpdateState, tool: ToolStatusRecord | undefined): boolean =>
  !isUpdating(state) && (state.phase === 'waiting_for_tasks' || Boolean(tool?.pendingVersion))

export function toolName(target: ToolUpdateTarget): string {
  const name = enumLabel('ExternalToolKind', target.kind)
  return target.ytDlpCore ? `${name} ${enumLabel('YtDlpChannelKind', target.ytDlpCore)}` : name
}

/** FFmpeg versions are named after the day; the builds of our own yt-dlp also by their commit, as a day can have several. */
export function shortToolVersion(target: ToolUpdateTarget, version: string | null | undefined, releaseTag: string | null | undefined): string {
  if (!version) return t('common.unknown')
  const day = target.kind === 'ffmpeg' ? /(?:^|-)(20\d{2})(\d{2})(\d{2})$/.exec(version) : null
  if (day) return t('settings.updates.builtOn', { date: `${day[1]}-${day[2]}-${day[3]}` })
  const commit = target.ytDlpCore === 'sabr' ? /^sabr-([0-9a-f]{7})/.exec(releaseTag ?? '')?.[1] : undefined
  return commit ? `${version} (${commit})` : version
}

function versionChange(state: ToolUpdateState, tool: ToolStatusRecord): string {
  const { target, release } = state
  // Installed before releases were recorded: being up to date tells that it is the newest one.
  const have = shortToolVersion(target, tool.version, tool.releaseTag ?? (release?.verdict === 'up_to_date' ? release.latestReleaseTag : null))
  if (!release?.latestVersion || (release.verdict !== 'update' && release.verdict !== 'optional_update')) return have
  const latest = shortToolVersion(target, release.latestVersion, release.latestReleaseTag)
  // Just installed, and the result of the check is older than that.
  return have === latest ? have : `${have} → ${latest}`
}

/** The line under the name: which version, and what the last check said about it. */
export function toolSummary(state: ToolUpdateState, tool: ToolStatusRecord | undefined): string {
  if (!tool?.exists) return t(state.target.kind === 'yt_dlp' ? 'settings.updates.missingCore' : 'settings.updates.missing')
  const { release, phase } = state
  const parts = [versionChange(state, tool)]
  // A release that was waiting has just been put in place when only the check still says so.
  if (isUpdating(state) || waitsForTasks(state, tool) || release?.statusCode === 'tool_pending_apply') return parts[0]

  if (state.errorCode && phase !== 'failed') parts.push(t('settings.updates.checkFailed'))
  if (release?.statusCode === 'toolchain_rate_limited') {
    const minutes = Math.ceil((release.rateLimitResetSeconds ?? 0) / 60)
    parts.push(minutes > 0 ? t('settings.updates.rateLimitedMinutes', { minutes }) : (presentToolchainStatus(release.statusCode) ?? ''))
  } else if (release && !state.errorCode) {
    const reason = state.target.kind === 'pot_provider' ? null : (release.statusCode ?? tool.statusCode)
    if (reason) parts.push(presentToolchainStatus(reason) ?? '')
    if (release.verdict !== 'update' && !(release.verdict === 'unknown' && reason)) parts.push(enumLabel('ToolUpdateVerdict', release.verdict))
    if (release.verdict === 'update' && release.latestPublishedAtUtc) parts.push(t('settings.updates.publishedOn', { date: formatDate(release.latestPublishedAtUtc) }))
    if (state.target.kind === 'ffmpeg' && /^20\d{6}$/.test(release.latestVersion ?? '')) parts.push(t('settings.updates.byDateOnly'))
  }
  return parts.filter(Boolean).join(' · ')
}

/** “第 1 步，共 3 步：下载 · 87 / 208 MB · 7.8 MB/s” */
export function updateStep(state: ToolUpdateState): string {
  if (state.phase === 'queued') return enumLabel('ToolUpdatePhase', 'queued')
  const parts = [t('settings.updates.step', { step: state.step, count: state.stepCount, name: enumLabel('ToolUpdatePhase', state.phase) })]
  if (state.phase === 'downloading' && state.downloadedBytes > 0) {
    parts.push(state.totalBytes ? `${formatBytes(state.downloadedBytes)} / ${formatBytes(state.totalBytes)}` : formatBytes(state.downloadedBytes))
    if (state.speedBytesPerSec) parts.push(formatSpeed(state.speedBytesPerSec))
  }
  return parts.join(' · ')
}

/** How much is downloaded: stays full in the steps after it. Null while the size is not known. */
export function updatePercent(state: ToolUpdateState): number | null {
  if (state.phase === 'queued') return 0
  if (state.phase !== 'downloading') return 100
  return state.totalBytes ? (state.downloadedBytes / state.totalBytes) * 100 : null
}

export function updateFailure(state: ToolUpdateState, tool: ToolStatusRecord | undefined): string {
  const reason = presentRpcError(new HostRpcError(state.errorCode ?? 'tool_install_failed', state.errorParameters)).replace(/[.。]$/, '')
  return t(tool?.exists ? 'settings.updates.updateFailed' : 'settings.updates.downloadFailed', { reason })
}

/** Why the verification component does not work, or null when it does. */
export function verificationProblem(
  tool: ToolStatusRecord | undefined,
  status: PotDiagnosticStatus | null,
  enabled: boolean,
): { text: string; canRepair: boolean } | null {
  if (!tool?.exists) return null
  const code = status?.statusCode ?? tool.statusCode
  if (tool.pendingVersion || code === 'pot_pending_apply' || code === 'tool_pending_apply') return null
  const unhealthy = Boolean(code) && code !== 'pot_healthy' && (enabled || code !== 'pot_server_stopped')
  const stopped = enabled && status !== null && (!status.denoReady || !status.serverRunning)
  if (!unhealthy && !stopped && tool.compatible) return null
  const detail = unhealthy ? presentToolchainStatus(code) : null
  return {
    text: detail ? t('settings.updates.potBrokenDetail', { detail }) : t('settings.updates.potBroken'),
    // Repairing installs the same version again, which does not help against a Deno it cannot run on.
    canRepair: code !== 'pot_runtime_incompatible',
  }
}
