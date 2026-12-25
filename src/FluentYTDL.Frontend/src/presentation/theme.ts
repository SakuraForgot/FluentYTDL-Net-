import type { AppBackdropKind, AppThemeMode, UiMaterialKind } from '../contracts/generated'
import { useSkinStore } from '../stores/useSkinStore'
import { crossFade } from './crossFade'

export interface AppearanceInput {
  theme: AppThemeMode
  backdrop: AppBackdropKind
  systemPrefersDark: boolean
  systemAccentColor: string | null
  isWebView: boolean
}

function relativeLuminance(hex: string): number {
  const n = Number.parseInt(hex.slice(1), 16)
  const channels = [(n >> 16) & 0xff, (n >> 8) & 0xff, n & 0xff].map((c) => {
    const s = c / 255
    return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4)
  })
  return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2]
}

export function isValidHexColor(value: string | null | undefined): value is string {
  return typeof value === 'string' && /^#[0-9a-fA-F]{6}$/.test(value.trim())
}

export function resolveIsDark(theme: AppThemeMode, systemPrefersDark: boolean): boolean {
  if (theme === 'dark') return true
  if (theme === 'light') return false
  return systemPrefersDark
}

let lastDarkState: boolean | null = null

/** Makes a change that may switch light and dark, or the skin; the page fades over if it does. */
export function changeAppearance(
  next: { theme: AppThemeMode; systemPrefersDark: boolean; material: UiMaterialKind },
  change: () => void,
): Promise<void> {
  const dark = resolveIsDark(next.theme, next.systemPrefersDark)
  const switches = lastDarkState !== null && (lastDarkState !== dark || useSkinStore.getState().material !== next.material)
  return crossFade(switches, change)
}

export function applyAppearance(input: AppearanceInput): void {
  if (typeof document === 'undefined') return
  const root = document.documentElement
  const dark = resolveIsDark(input.theme, input.systemPrefersDark)

  if (lastDarkState !== null && lastDarkState !== dark) {
    root.setAttribute('data-theme-switching', 'true')
    window.requestAnimationFrame(() => {
      window.requestAnimationFrame(() => {
        root.removeAttribute('data-theme-switching')
      })
    })
  }
  lastDarkState = dark

  root.setAttribute('data-theme', dark ? 'dark' : 'light')
  root.classList.toggle('dark', dark)
  root.setAttribute('data-backdrop', input.isWebView ? input.backdrop : 'solid')
  root.setAttribute('data-webview', input.isWebView ? 'true' : 'false')
  useSkinStore.getState().syncDom()

  if (isValidHexColor(input.systemAccentColor)) {
    const hex = input.systemAccentColor.trim()
    root.style.setProperty('--system-accent', hex)
    root.style.setProperty('--system-accent-fg', relativeLuminance(hex) > 0.35 ? '#000000' : '#FFFFFF')
  } else {
    root.style.removeProperty('--system-accent')
    root.style.removeProperty('--system-accent-fg')
  }
}
