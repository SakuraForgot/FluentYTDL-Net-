import { flushSync } from 'react-dom'
import { sendAppearanceFade } from '@/services/hostBridge'

/** Changes waiting for the old page to be pictured; null when no fade is about to start. */
let waiting: (() => void)[] | null = null

function canFade(): boolean {
  return (
    typeof document !== 'undefined' &&
    typeof document.startViewTransition === 'function' &&
    document.visibilityState === 'visible' &&
    !window.matchMedia('(prefers-reduced-motion: reduce)').matches
  )
}

/**
 * Makes a change and, if it switches theme or skin, fades from the old page to the new one.
 * One save reaches the page twice, as a push and as the reply: what comes in before the fade starts joins it,
 * since a second fade would cut the first short. Resolves once the change is made, not when the fade ends.
 * The length is in styles.css (::view-transition) and, for what the host paints, AppearanceFadeMs in Win32WindowChrome.cs.
 */
export function crossFade(switches: boolean, change: () => void): Promise<void> {
  if (waiting) {
    const queue = waiting
    return new Promise((resolve) => {
      queue.push(() => {
        change()
        resolve()
      })
    })
  }
  if (!switches || !canFade()) {
    change()
    return Promise.resolve()
  }

  waiting = [change]
  const fade = document.startViewTransition(() => {
    const changes = waiting ?? []
    waiting = null
    flushSync(() => changes.forEach((run) => run()))
  })
  // The next switch, or hiding the window, ends the fade early. The change is made all the same.
  fade.ready.then(sendAppearanceFade, () => undefined)
  return fade.updateCallbackDone
}
