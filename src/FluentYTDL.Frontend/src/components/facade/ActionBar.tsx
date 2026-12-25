import { useSyncExternalStore, type ReactNode } from 'react'
import { createPortal } from 'react-dom'

let slotEl: HTMLElement | null = null
const listeners = new Set<() => void>()

function setSlot(el: HTMLElement | null) {
  slotEl = el
  for (const notify of listeners) notify()
}

function subscribe(notify: () => void) {
  listeners.add(notify)
  return () => {
    listeners.delete(notify)
  }
}

/** Where pinned action bars live: a sibling of the scrolling page, so a bar never covers page content. */
export function ActionBarSlot() {
  return <div ref={setSlot} className="app-action-slot shrink-0" />
}

/** Renders a page's primary actions into the pinned slot, aligned with the page column. */
export function ActionBar({ children }: { children: ReactNode }) {
  const slot = useSyncExternalStore(subscribe, () => slotEl)
  if (!slot) return null
  return createPortal(
    <div className="px-5 sm:px-7">
      <div className="mx-auto w-full max-w-[1040px]">{children}</div>
    </div>,
    slot,
  )
}
