// Remembers links copied inside this app, so clipboard monitoring never downloads them again by itself.
let lastCopied = ''

const normalize = (text: string) => text.split(/\s+/).filter(Boolean).join('\n')

export async function copyLinks(text: string): Promise<void> {
  lastCopied = normalize(text)
  await navigator.clipboard.writeText(text)
}

export function isOwnCopy(urls: readonly string[]): boolean {
  return lastCopied !== '' && normalize(urls.join('\n')) === lastCopied
}

function rememberSelection(): void {
  const field = document.activeElement
  const text =
    field instanceof HTMLTextAreaElement || field instanceof HTMLInputElement
      ? field.value.slice(field.selectionStart ?? 0, field.selectionEnd ?? 0)
      : String(window.getSelection() ?? '')
  if (text.trim()) lastCopied = normalize(text)
}

document.addEventListener('copy', rememberSelection)
document.addEventListener('cut', rememberSelection)
