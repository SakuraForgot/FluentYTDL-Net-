// How the state of an update of the program reads on the settings page.
import type { AppUpdateState } from '@/contracts/generated'
import { t } from '@/i18n'
import { HostRpcError } from '@/services/hostBridge'
import { presentRpcError } from './diagnostics'
import { enumLabel } from './enums'
import { formatBytes, formatDate, formatSpeed, formatWhen } from './format'

export const isPreparing = (update: AppUpdateState): boolean => update.phase === 'downloading' || update.phase === 'verifying'

const reasonOf = (update: AppUpdateState) =>
  presentRpcError(new HostRpcError(update.errorCode!, update.errorParameters)).replace(/[.。]$/, '')

/** The line under the version. */
export function appUpdateSummary(update: AppUpdateState | null): string {
  if (!update || update.checking) return t('settings.updates.checking')
  const { release, phase } = update
  if (phase === 'restarting') return t('settings.appUpdate.restarting')
  if (release && phase === 'ready') return t('settings.appUpdate.ready', { version: release.version })
  if (update.errorCode && phase === 'idle') return t('settings.appUpdate.checkFailed', { reason: reasonOf(update) })
  if (!release) return update.checkedAtUtc ? t('settings.appUpdate.newest', { when: formatWhen(update.checkedAtUtc) }) : ''
  if (update.skipped) return t('settings.appUpdate.skipped', { version: release.version })
  const parts = [t('settings.appUpdate.available', { version: release.version })]
  if (release.publishedAtUtc) parts.push(t('settings.updates.publishedOn', { date: formatDate(release.publishedAtUtc) }))
  if (release.package) parts.push(formatBytes(release.package.size))
  return parts.join(' · ')
}

export function appUpdateStep(update: AppUpdateState): string {
  const parts = [enumLabel('AppUpdatePhase', update.phase)]
  if (update.phase === 'downloading' && update.downloadedBytes > 0) {
    parts.push(update.totalBytes ? `${formatBytes(update.downloadedBytes)} / ${formatBytes(update.totalBytes)}` : formatBytes(update.downloadedBytes))
    if (update.speedBytesPerSec) parts.push(formatSpeed(update.speedBytesPerSec))
  }
  return parts.join(' · ')
}

/** What went wrong: now, or at the last restart to update. */
export function appUpdateProblem(update: AppUpdateState): string | null {
  if (update.phase === 'failed') return t('settings.appUpdate.failed', { reason: reasonOf(update) })
  if (!update.lastFailure || update.phase !== 'idle') return null
  const { version, reason } = update.lastFailure
  return t('settings.appUpdate.takenBack', { version, reason: enumLabel('AppUpdateFailureReason', reason) })
}

export interface NoteLine {
  kind: 'heading' | 'item' | 'text'
  text: string
}

/** Release notes are written in Markdown; headings, lists and plain text are all they need here. */
export function noteLines(notes: string): NoteLine[] {
  return notes
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter(Boolean)
    .map((line) => {
      const [, mark, rest] = /^(#{1,6}|[-*])\s+(.*)$/.exec(line) ?? [null, '', line]
      const text = rest.replace(/\[([^\]]+)\]\([^)]+\)/g, '$1').replace(/\*\*|`/g, '')
      return { kind: mark.startsWith('#') ? 'heading' : mark ? 'item' : 'text', text }
    })
}
