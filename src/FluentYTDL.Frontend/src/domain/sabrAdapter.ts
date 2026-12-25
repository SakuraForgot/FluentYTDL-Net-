import type { YtDlpChannelKind } from '../contracts/generated'

/**
 * Central frontend toggle & adapter for experimental YouTube SABR workarounds
 * (`yt-dlp-sabr-fix` channel and DevTools SABR account simulation).
 * When upstream yt-dlp removes or replaces provisional SABR handling, flip these
 * constants (or remove this module) without touching guest mode or component logic.
 */
export const SABR_WORKAROUND_ENABLED = true

export const SHOW_DEV_SABR_SIMULATION = SABR_WORKAROUND_ENABLED

export const AVAILABLE_YTDLP_CHANNELS: readonly YtDlpChannelKind[] = SABR_WORKAROUND_ENABLED
  ? (['sabr', 'stable', 'nightly', 'master'] as const)
  : (['stable', 'nightly', 'master'] as const)

export const DEFAULT_YTDLP_CHANNEL: YtDlpChannelKind = SABR_WORKAROUND_ENABLED ? 'sabr' : 'stable'

export function resolveEffectiveYtDlpChannel(
  channel: YtDlpChannelKind | null | undefined,
): YtDlpChannelKind {
  if (!channel) {
    return DEFAULT_YTDLP_CHANNEL
  }

  if (!SABR_WORKAROUND_ENABLED && channel === 'sabr') {
    return 'stable'
  }

  return channel
}
