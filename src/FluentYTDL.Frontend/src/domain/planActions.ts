import { cloneConfig, type MediaConfig } from './mediaConfig'

/**
 * Applies a plan-note quick-fix code to a MediaConfig or returns the settings route to jump to
 * when the fix requires account/component/settings changes.
 */
export function resolvePlanNoteAction(
  actionCode: string,
  current: MediaConfig,
): { nextConfig?: MediaConfig; settingsSection?: 'account' | 'components' | 'download' } {
  const next = cloneConfig(current)
  switch (actionCode) {
    case 'container_auto':
      next.container = 'auto'
      return { nextConfig: next }
    case 'switch_container_mkv':
      next.container = 'mkv'
      return { nextConfig: next }
    case 'subtitles_external':
      next.subMode = 'file'
      return { nextConfig: next }
    case 'clip_off':
      next.clip.on = false
      return { nextConfig: next }
    case 'audio_original':
      next.audioFmt = 'best_original'
      return { nextConfig: next }
    case 'subtitles_off':
      next.subsOn = false
      return { nextConfig: next }
    case 'login_youtube':
      return { settingsSection: 'account' }
    case 'enable_pot':
      return { settingsSection: 'components' }
    case 'relax_quality_floor':
      return { settingsSection: 'download' }
    default:
      return {}
  }
}
