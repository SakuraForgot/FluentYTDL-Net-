// Carries out the action chosen in settings when the clipboard monitor finds links.
import { useLayoutEffect } from 'react'
import { isOwnCopy } from '@/services/ownClipboard'
import { useAppStore } from '@/stores/useAppStore'
import { useQuickDownloadStore } from '@/stores/useQuickDownloadStore'

/** Mounted in the main window only: the host tells every open window about new links. */
export function useClipboardAction(): void {
  const prompt = useAppStore((s) => s.clipboardPrompt)

  // Before paint, so the banner does not flash when the links are handled automatically.
  useLayoutEffect(() => {
    const app = useAppStore.getState()
    if (!prompt || app.clipboardPrompt !== prompt) return
    // Read once per detection: changing the setting later must not act on a banner that is already open.
    const mode = app.settings?.clipboardActionMode ?? 'prompt'
    if (mode === 'prompt' || isOwnCopy(prompt.urls)) return

    app.dismissClipboardPrompt()
    const text = prompt.urls.join('\n')
    if (mode === 'quick_download') {
      void useQuickDownloadStore.getState().run(text, 'clipboard')
    } else {
      app.setPendingExternalUrl(text)
      app.navigateTo('workbench')
    }
  }, [prompt])
}
