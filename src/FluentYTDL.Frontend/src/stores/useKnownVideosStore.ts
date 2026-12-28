// Which videos of the open list were downloaded before or are on their way. They start unticked; ticking one downloads it again.
import { create } from 'zustand'
import type { FindKnownVideosRequest, FindKnownVideosResponse, MediaSummary } from '@/contracts/generated'
import { deliverToMode } from '@/domain/mediaConfig'
import { invokeCommand } from '@/services/hostBridge'
import { useWorkbenchStore } from './useWorkbenchStore'

interface KnownVideosState {
  ids: ReadonlySet<string>
  /** Called for every part of a list that arrives. */
  check: (items: readonly MediaSummary[]) => Promise<void>
}

export const useKnownVideosStore = create<KnownVideosState>((set, get) => ({
  ids: new Set(),

  check: async (items) => {
    if (items.length === 0) return
    try {
      const res = await invokeCommand<FindKnownVideosRequest, FindKnownVideosResponse>('tasks.find_known', {
        urls: items.map((x) => x.canonicalUrl),
        deliveryMode: deliverToMode(useWorkbenchStore.getState().batchConfig.deliver),
      })
      const urls = new Set(res.urls)
      const known = items.filter((x) => urls.has(x.canonicalUrl)).map((x) => x.mediaId)
      const ids = new Set(get().ids)
      for (const item of items) ids.delete(item.mediaId)
      for (const id of known) ids.add(id)
      set({ ids })
      if (!res.deselect || known.length === 0) return

      const { playlistSelectedIds, setPlaylistSelectedIds } = useWorkbenchStore.getState()
      const selected = new Set(playlistSelectedIds)
      for (const id of known) selected.delete(id)
      setPlaylistSelectedIds(selected)
    } catch {
      // Without an answer the list works as before: everything stays ticked.
    }
  },
}))
