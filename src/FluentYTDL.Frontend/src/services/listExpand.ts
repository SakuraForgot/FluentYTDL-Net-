// Asks the host to turn links into one item per video. The host decides whether to queue, ask or pick.
import type { DeliveryMode, ExpandForDownloadRequest, ExpandForDownloadResponse, ParsedUrlTarget } from '../contracts/generated'
import { buildChannelTabUrl, isChannelTarget, normalizeChannelTab } from '../domain/channelTabs'
import { invokeCommand } from './hostBridge'

export function expandForDownload(
  targets: readonly ParsedUrlTarget[],
  deliveryMode: DeliveryMode,
  forPicking = false,
): Promise<ExpandForDownloadResponse> {
  // A bare channel link lists its tabs, not its videos.
  const readable = targets.map((target) =>
    isChannelTarget(target)
      ? { ...target, normalizedUrl: buildChannelTabUrl(target.normalizedUrl, normalizeChannelTab(target.channelTab)) }
      : target,
  )
  return invokeCommand<ExpandForDownloadRequest, ExpandForDownloadResponse>(
    'extract.expand_for_download',
    { targets: readable, forPicking, deliveryMode },
    { timeoutMs: 600_000 },
  )
}
