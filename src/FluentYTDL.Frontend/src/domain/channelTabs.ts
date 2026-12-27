// Which page of a channel is read when a channel link is opened or downloaded.
import type { ChannelTabKind, ParsedUrlTarget } from '../contracts/generated'

export function isChannelTarget(target: ParsedUrlTarget | null | undefined): boolean {
  return Boolean(target && (target.targetKind === 'yt_channel' || target.targetKind === 'yt_custom_path'))
}

export function normalizeChannelTab(tab: ChannelTabKind | null | undefined): ChannelTabKind {
  return tab === 'shorts' || tab === 'streams' ? tab : 'videos'
}

export function buildChannelTabUrl(baseUrl: string, tab: ChannelTabKind): string {
  try {
    const u = new URL(baseUrl)
    const cleaned = u.pathname
      .replace(/\/+$/, '')
      .replace(/\/(videos|shorts|streams|releases|playlists|podcasts|featured)$/i, '')
    u.pathname = `${cleaned}/${tab}`
    u.search = ''
    return u.toString()
  } catch {
    return baseUrl
  }
}
