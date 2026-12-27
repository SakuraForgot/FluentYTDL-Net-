import type { YtDlpChannelKind } from '../contracts/generated'

/**
 * Frontend switch for the experimental YouTube SABR workarounds (the self-made SABR core and the DevTools
 * SABR account simulation). Flip it once the official yt-dlp handles SABR.
 */
export const SABR_WORKAROUND_ENABLED = true

export const SHOW_DEV_SABR_SIMULATION = SABR_WORKAROUND_ENABLED

export const YTDLP_CORES: readonly YtDlpChannelKind[] = SABR_WORKAROUND_ENABLED
  ? ['stable', 'nightly', 'master', 'sabr']
  : ['stable', 'nightly', 'master']
