import { enumLabel } from './enums'
import {
  CONTAINER_UPGRADED_DIAGNOSTIC_PREFIX,
  type CookieImportResult,
  type DiagnosisResult,
  type RouteFailure,
  type ExecutionPlan,
  type ParsedUrlTarget,
  type PlanDiagnostic,
  type PlanDiagnosticSeverity,
  type PotDiagnosticStatus,
  type ToolReleaseCheckResult,
  type ToolStatusRecord,
} from '../contracts/generated'
import { hasMessage, t, td } from '../i18n'
import { HostRpcError } from '../services/hostBridge'
import { languageName, reportUnmapped } from './enums'

export interface PresentedPlanNote {
  id: string
  code: string
  severity: PlanDiagnosticSeverity
  title: string
  body: string
  actionCode: string | null
  actionLabel: string | null
}

export interface PresentedTaskProblem {
  code: string
  what: string
  how: string
  primaryFixCode: string | null
  primaryFixLabel: string | null
  hasSkipAlt: boolean
  notes: string[]
  rawTech: string
}

function interpolatePlanParams(code: string, params: Readonly<Record<string, string>>): Record<string, string> {
  const out: Record<string, string> = { ...params }
  if (code.startsWith(CONTAINER_UPGRADED_DIAGNOSTIC_PREFIX)) {
    if (out.from) out.from = out.from.toUpperCase()
    if (out.to) out.to = out.to.toUpperCase()
  }
  if (out.codec) {
    const mapped = td(`enum.VideoCodecFamily.${out.codec}`) ?? td(`enum.AudioCodecFamily.${out.codec}`)
    if (mapped) out.codec = mapped
  }
  if (out.missed) {
    out.missed = out.missed
      .split(',')
      .map((s) => s.trim())
      .filter(Boolean)
      .map((c) => languageName(c))
      .join(', ')
  }
  return out
}

export function isSubtitlePlanNote(code: string): boolean {
  return (
    code.startsWith('subtitle_') ||
    code === 'explicit_subtitle_missing' ||
    code === 'clip_disables_subtitles'
  )
}

export function presentPlanDiagnostic(d: PlanDiagnostic, index = 0): PresentedPlanNote {
  const vars = interpolatePlanParams(d.code, d.parameters)
  const known = hasMessage(`diag.${d.code}.title`)
  if (!known) reportUnmapped('plan_diagnostic', d.code)

  const title = (known ? td(`diag.${d.code}.title`, vars) : undefined) ?? t('diag._fallback.title')
  const body = (known ? td(`diag.${d.code}.body`, vars) : undefined) ?? t('diag._fallback.body')

  let actionLabel: string | null = null
  if (d.suggestedActionCode) {
    const act = td(`planAction.${d.suggestedActionCode}`)
    if (act) actionLabel = act
    else reportUnmapped('plan_action', d.suggestedActionCode)
  }

  return {
    id: `${d.code}-${index}-${JSON.stringify(d.parameters)}`,
    code: d.code,
    severity: d.severity,
    title,
    body,
    actionCode: d.suggestedActionCode,
    actionLabel,
  }
}

export function presentPlanNotes(plan: ExecutionPlan | null | undefined): PresentedPlanNote[] {
  if (!plan) return []
  return plan.diagnostics.map((d, idx) => presentPlanDiagnostic(d, idx))
}

export function presentBlockedReason(code: string | null | undefined): string {
  if (!code) return t('diag._fallback.title')
  const hit = td(`diag.${code}.title`)
  if (hit !== undefined) return hit
  reportUnmapped('plan_blocked', code)
  return t('diag._fallback.title')
}

export function presentDiagnosis(rawJson: string | null | undefined, statusDetailCode?: string | null): PresentedTaskProblem | null {
  let parsed: DiagnosisResult | null = null
  if (rawJson) {
    try {
      parsed = JSON.parse(rawJson) as DiagnosisResult
    } catch {
      parsed = null
    }
  }

  const code = parsed?.code ?? (statusDetailCode || 'unknown')
  const known = hasMessage(`diag.${code}.title`)
  if (!known) reportUnmapped('diagnosis', code)

  const what = (known ? td(`diag.${code}.title`) : undefined) ?? t('diag._fallback.title')
  const how = (known ? td(`diag.${code}.body`) : undefined) ?? t('diag._fallback.body')

  const fixCode = parsed?.fixActionCode ?? null
  let fixLabel: string | null = null
  if (fixCode) {
    const mapped = td(`fixAction.${fixCode}`)
    if (mapped) fixLabel = mapped
    else reportUnmapped('fix_action', fixCode)
  }

  const notes: string[] = []
  for (const noteCode of parsed?.extraNoteCodes ?? []) {
    const text = td(`diagNote.${noteCode}`)
    if (text) notes.push(text)
    else reportUnmapped('diag_note', noteCode)
  }

  const routes = presentRouteFailures(parsed?.routeFailures)

  const techLines: string[] = [`code: ${code}`]
  if (parsed?.phase) techLines.push(`phase: ${parsed.phase} (exit ${parsed.exitCode})`)
  if (fixCode) techLines.push(`fixAction: ${fixCode}`)
  if (parsed?.rawTail) techLines.push('', parsed.rawTail.trim())

  return {
    code,
    what,
    how,
    primaryFixCode: fixCode,
    primaryFixLabel: fixLabel,
    hasSkipAlt: code === 'members_only' || code === 'private_video' || code === 'video_removed' || code === 'video_unavailable',
    notes: routes ? [...notes, routes] : notes,
    rawTech: techLines.join('\n'),
  }
}

/** Names what stopped each route, when more than one was tried. */
export function presentRouteFailures(failures: readonly RouteFailure[] | null | undefined): string | null {
  if (!failures || failures.length < 2) return null
  return failures
    .map((f) =>
      t('workbench.routeFailure', {
        identity: enumLabel('RouteIdentityKind', f.identity),
        core: enumLabel('YtDlpChannelKind', f.core),
        reason: td(`diag.${f.code}.title`) ?? t('diag._fallback.title'),
      }),
    )
    .join(' ')
}

export function presentUrlRejection(code: string | null | undefined): { title: string; body: string } {
  if (!code) {
    return {
      title: t('workbench.detectBadFallback'),
      body: '',
    }
  }
  const title = td(`urlReject.${code}.title`)
  const body = td(`urlReject.${code}.body`) ?? ''
  if (title === undefined) {
    reportUnmapped('url_rejection', code)
    return { title: t('workbench.detectBadFallback'), body: '' }
  }
  return { title, body }
}

export function presentUrlDetection(targets: readonly ParsedUrlTarget[]): {
  ok: boolean
  tone: 'idle' | 'ok' | 'bad'
  text: string
  hint: string
  acceptedCount: number
  rejectedCount: number
} {
  if (targets.length === 0) {
    return { ok: false, tone: 'idle', text: t('workbench.detectIdle'), hint: '', acceptedCount: 0, rejectedCount: 0 }
  }

  const accepted = targets.filter((x) => x.accepted)
  const rejected = targets.filter((x) => !x.accepted)

  if (accepted.length === 0) {
    const first = presentUrlRejection(rejected[0]?.rejectionCode)
    return {
      ok: false,
      tone: 'bad',
      text: first.title,
      hint: first.body,
      acceptedCount: 0,
      rejectedCount: rejected.length,
    }
  }

  if (accepted.length > 1 || (accepted.length >= 1 && rejected.length >= 1)) {
    const text = rejected.length > 0
      ? t('workbench.detectPartialBad', { ok: accepted.length, bad: rejected.length })
      : t('workbench.detectBatch', { count: accepted.length })
    return { ok: true, tone: 'ok', text, hint: '', acceptedCount: accepted.length, rejectedCount: rejected.length }
  }

  const single = accepted[0]
  switch (single.targetKind) {
    case 'yt_video_in_playlist':
      return { ok: true, tone: 'ok', text: t('workbench.detectCompound'), hint: '', acceptedCount: 1, rejectedCount: 0 }
    case 'yt_playlist':
      return { ok: true, tone: 'ok', text: t('workbench.detectPlaylist'), hint: '', acceptedCount: 1, rejectedCount: 0 }
    case 'yt_channel':
    case 'yt_custom_path':
      return { ok: true, tone: 'ok', text: t('workbench.detectChannel'), hint: '', acceptedCount: 1, rejectedCount: 0 }
    case 'yt_search':
      return { ok: true, tone: 'ok', text: t('workbench.detectSearch'), hint: '', acceptedCount: 1, rejectedCount: 0 }
    case 'x_status':
      return { ok: true, tone: 'ok', text: t('workbench.detectX'), hint: '', acceptedCount: 1, rejectedCount: 0 }
    default:
      return { ok: true, tone: 'ok', text: t('workbench.detectSingle'), hint: '', acceptedCount: 1, rejectedCount: 0 }
  }
}

export function presentDiagnosisOrRejectionCode(code: string, extraNotesRaw?: string | null): string | null {
  const diagTitle = td(`diag.${code}.title`)
  if (diagTitle !== undefined) {
    const diagBody = td(`diag.${code}.body`)
    const notes = (extraNotesRaw ?? '')
      .split(',')
      .map((s) => s.trim())
      .filter(Boolean)
      .map((noteCode) => td(`diagNote.${noteCode}`))
      .filter((msg): msg is string => Boolean(msg))
    return [diagTitle, diagBody, ...notes].filter(Boolean).join(' · ')
  }
  const rejectTitle = td(`urlReject.${code}.title`)
  if (rejectTitle !== undefined) {
    const rejectBody = td(`urlReject.${code}.body`)
    return [rejectTitle, rejectBody].filter(Boolean).join(' · ')
  }
  return null
}

export function presentRpcError(err: unknown): string {
  if (err instanceof HostRpcError) {
    const mapped = td(`ipcError.${err.code}`, err.parameters ?? undefined)
    if (mapped !== undefined) return mapped
    const diagMapped = presentDiagnosisOrRejectionCode(err.code, err.parameters?.extraNotes)
    if (diagMapped !== null) {
      const failures = err.parameters?.routeFailures
      const routes = presentRouteFailures(failures ? (JSON.parse(failures) as RouteFailure[]) : null)
      return routes ? `${diagMapped} ${routes}` : diagMapped
    }
    reportUnmapped('ipc_error', err.code)
    return t('ipcError.ipc_command_failed')
  }
  return t('ipcError.ipc_command_failed')
}

export function presentCookieImportError(res: CookieImportResult): string {
  const code = res.errorCode ?? ''
  const mapped = code ? td(`cookieError.${code}`) : undefined
  if (mapped !== undefined) return mapped
  if (code) reportUnmapped('cookie_error', code)
  return t('ipcError.ipc_command_failed')
}

export function presentInspectionConflict(raw: string): string {
  if (raw.startsWith('tag_conflict:')) {
    return t('inspectConflict.tag_conflict')
  }
  const hit = td(`inspectConflict.${raw}`)
  if (hit !== undefined) return hit
  reportUnmapped('inspect_conflict', raw)
  return t('inspectConflict.tag_conflict')
}

export function presentPostProcessWarning(raw: string): string {
  const hit = td(`postWarn.${raw}`)
  if (hit !== undefined) return hit
  reportUnmapped('post_warn', raw)
  return t('diag._fallback.title')
}

export function presentToolchainStatus(code: string | null | undefined): string | null {
  if (!code) return null
  const hit = td(`toolchainStatus.${code}`)
  if (hit !== undefined) return hit
  reportUnmapped('toolchain_status', code)
  return t('diag._fallback.title')
}

function formatRateLimitedHint(rel: ToolReleaseCheckResult): string {
  if (rel.rateLimitResetSeconds && rel.rateLimitResetSeconds > 0) {
    const minutes = Math.max(1, Math.ceil(rel.rateLimitResetSeconds / 60))
    return t('settings.components.rateLimitedResetMinutes', { minutes })
  }
  return t('settings.components.rateLimited')
}

export function presentYtDlpDescription(
  tool: ToolStatusRecord | undefined,
  rel: ToolReleaseCheckResult | undefined,
): string {
  if (tool?.statusCode === 'tool_pending_apply' || Boolean(tool?.pendingVersion) || rel?.statusCode === 'tool_pending_apply') {
    return t('settings.components.potStatusPendingApply')
  }

  const ver = tool?.version ?? t('common.unknown')
  if (rel?.rateLimited || rel?.statusCode === 'toolchain_rate_limited') {
    const base = tool?.exists
      ? t('settings.components.installedVersion', { version: ver })
      : t('settings.cores.missing')
    return `${base} · ${formatRateLimitedHint(rel)}`
  }

  if (!tool?.exists) {
    if (rel?.updateAvailable && rel.latestVersion) {
      return t('settings.components.updateAvailable', {
        current: t('settings.cores.missing'),
        latest: rel.latestVersion,
      })
    }
    return t('settings.cores.missing')
  }

  if (rel?.updateAvailable && rel.latestVersion) {
    return t('settings.components.updateAvailable', { current: ver, latest: rel.latestVersion })
  }
  if (rel && !rel.updateAvailable) {
    return t('settings.components.upToDate', { version: ver })
  }
  return t('settings.components.installedVersion', { version: ver })
}

export function presentCompanionToolDescription(
  tool: ToolStatusRecord | undefined,
  rel: ToolReleaseCheckResult | undefined,
): string {
  if (tool?.statusCode === 'tool_pending_apply' || Boolean(tool?.pendingVersion) || rel?.statusCode === 'tool_pending_apply') {
    return t('settings.components.potStatusPendingApply')
  }

  const ver = tool?.version ?? t('common.unknown')
  if (rel?.rateLimited || rel?.statusCode === 'toolchain_rate_limited') {
    const base = tool?.exists
      ? t('settings.components.installedVersion', { version: ver })
      : t('settings.components.missingStatus')
    return `${base} · ${formatRateLimitedHint(rel)}`
  }

  if (!tool?.exists) {
    if (rel?.latestIncompatible && rel.latestVersion) {
      return t('settings.components.denoMissingIncompatible', { latest: rel.latestVersion })
    }
    if (rel?.latestVersion) {
      return t('settings.components.updateAvailable', {
        current: t('settings.components.missingStatus'),
        latest: rel.latestVersion,
      })
    }
    return t('settings.components.missingStatus')
  }

  if (tool.statusCode === 'ffmpeg_ffprobe_missing' || rel?.statusCode === 'ffmpeg_ffprobe_missing') {
    return t('settings.components.ffprobeMissingStatus', { version: ver })
  }
  if (tool.statusCode === 'ffmpeg_third_party_build' || rel?.statusCode === 'ffmpeg_third_party_build') {
    return t('settings.components.thirdPartyBuildStatus', { version: ver })
  }
  if (rel?.latestIncompatible && rel.latestVersion) {
    return t('settings.components.denoUpdateIncompatible', { current: ver, latest: rel.latestVersion })
  }
  if (!tool.compatible) {
    return t('settings.components.companionIncompatible', { version: ver })
  }
  if (rel?.statusCode === 'ffmpeg_fresh_within_window') {
    return t('settings.components.ffmpegFreshStatus', { version: ver })
  }
  if (rel?.updateAvailable && rel.latestVersion) {
    return t('settings.components.updateAvailable', { current: ver, latest: rel.latestVersion })
  }
  if (rel && !rel.updateAvailable) {
    return t('settings.components.upToDate', { version: ver })
  }
  return t('settings.components.installedVersion', { version: ver })
}

export interface VerificationComponentSummary {
  description: string
  tone: 'ok' | 'warn' | 'bad'
  canUpdate: boolean
  needsRepair: boolean
  pendingApply: boolean
  incompatible: boolean
}

export function presentVerificationComponentSummary(
  tool: ToolStatusRecord | undefined,
  potStatus: PotDiagnosticStatus | null,
  rel: ToolReleaseCheckResult | null,
  potEnabled: boolean,
): VerificationComponentSummary {
  const pendingVer = tool?.pendingVersion ?? potStatus?.pendingVersion ?? null
  const code = potStatus?.statusCode ?? tool?.statusCode ?? null
  const ver = tool?.version ?? potStatus?.version ?? null

  if (code === 'pot_pending_apply' || code === 'tool_pending_apply' || Boolean(pendingVer)) {
    return {
      description: t('settings.components.potStatusPendingApply'),
      tone: 'warn',
      canUpdate: false,
      needsRepair: false,
      pendingApply: true,
      incompatible: false,
    }
  }

  if (code === 'pot_runtime_incompatible') {
    const detail = presentToolchainStatus(code) ?? ''
    return {
      description: ver
        ? t('settings.components.potStatusIncompatible', { version: ver, detail })
        : t('settings.components.potStatusIncompatibleNoVer', { detail }),
      tone: 'bad',
      canUpdate: false,
      needsRepair: false,
      pendingApply: false,
      incompatible: true,
    }
  }

  const unhealthyCode =
    code !== null && code !== 'pot_healthy' && (potEnabled || code !== 'pot_server_stopped')
  const runtimeStopped = potEnabled && potStatus !== null && (!potStatus.denoReady || !potStatus.serverRunning)
  const bundleBroken = !tool?.exists || !tool.compatible

  if (unhealthyCode || runtimeStopped || bundleBroken) {
    let description: string
    if (!tool?.exists && (!code || code === 'pot_missing')) {
      description = t('settings.components.potStatusMissingRepair')
    } else if (ver && code && code !== 'pot_healthy') {
      description = t('settings.components.potStatusNeedsRepairDetail', {
        version: ver,
        detail: presentToolchainStatus(code) ?? '',
      })
    } else if (ver) {
      description = t('settings.components.potStatusNeedsRepair', { version: ver })
    } else {
      const detail = code ? presentToolchainStatus(code) : null
      description = detail
        ? t('settings.components.potStatusNeedsRepairNoVer', { detail })
        : t('settings.components.potStatusMissingRepair')
    }

    return {
      description,
      tone: 'warn',
      canUpdate: Boolean(rel?.updateAvailable && rel.downloadUrl && (potStatus?.denoReady ?? true)),
      needsRepair: true,
      pendingApply: false,
      incompatible: false,
    }
  }

  const displayVer = ver ?? t('common.unknown')
  if (rel?.rateLimited || rel?.statusCode === 'toolchain_rate_limited') {
    return {
      description: t('settings.components.potStatusRateLimited', {
        version: displayVer,
        hint: formatRateLimitedHint(rel),
      }),
      tone: 'warn',
      canUpdate: false,
      needsRepair: false,
      pendingApply: false,
      incompatible: false,
    }
  }
  if (rel?.updateAvailable && rel.latestVersion) {
    return {
      description: t('settings.components.potStatusUpdateAvailable', {
        current: displayVer,
        latest: rel.latestVersion,
      }),
      tone: 'ok',
      canUpdate: Boolean(rel.downloadUrl),
      needsRepair: false,
      pendingApply: false,
      incompatible: false,
    }
  }

  if (rel && !rel.updateAvailable) {
    return {
      description: t('settings.components.potStatusUpToDate', { version: displayVer }),
      tone: 'ok',
      canUpdate: false,
      needsRepair: false,
      pendingApply: false,
      incompatible: false,
    }
  }

  return {
    description: t('settings.components.potStatusNormal', { version: displayVer }),
    tone: 'ok',
    canUpdate: false,
    needsRepair: false,
    pendingApply: false,
    incompatible: false,
  }
}
