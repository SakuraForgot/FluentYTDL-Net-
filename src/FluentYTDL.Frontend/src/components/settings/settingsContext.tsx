import { createContext, useCallback, useContext, useRef, useState, type ReactNode } from 'react'
import type { AppSettings } from '@/contracts/generated'
import { useI18n } from '@/i18n'
import { presentRpcError } from '@/presentation/diagnostics'
import { useAppStore } from '@/stores/useAppStore'

export interface ShellToggles {
  desktopShortcutEnabled?: boolean | null
  startMenuShortcutEnabled?: boolean | null
  toolsInUserPath?: boolean | null
}

export interface SettingsContextValue {
  savedCard: string | null
  cardErrors: Record<string, string>
  savingCard: string | null
  commitCard: (
    cardKey: string,
    mutator?: (draft: AppSettings) => AppSettings,
    shellToggles?: ShellToggles,
  ) => Promise<boolean>
  flashSaved: (cardKey: string) => void
  setCardError: (cardKey: string, reason: string) => void
  clearCardError: (cardKey: string) => void
}

const SettingsCtx = createContext<SettingsContextValue | null>(null)

export function SettingsProvider({ children }: { children: ReactNode }) {
  const { t } = useI18n()
  const settings = useAppStore((s) => s.settings)
  const saveSettings = useAppStore((s) => s.saveSettings)

  const [savedCard, setSavedCard] = useState<string | null>(null)
  const [cardErrors, setCardErrors] = useState<Record<string, string>>({})
  const [savingCard, setSavingCard] = useState<string | null>(null)
  const timerRef = useRef<number | null>(null)

  const flashSaved = useCallback((cardKey: string) => {
    if (timerRef.current !== null) window.clearTimeout(timerRef.current)
    setSavedCard(null)
    window.setTimeout(() => {
      setSavedCard(cardKey)
      timerRef.current = window.setTimeout(() => {
        setSavedCard((cur) => (cur === cardKey ? null : cur))
      }, 1300)
    }, 10)
  }, [])

  const setCardError = useCallback((cardKey: string, reason: string) => {
    setCardErrors((prev) => ({ ...prev, [cardKey]: reason }))
  }, [])

  const clearCardError = useCallback((cardKey: string) => {
    setCardErrors((prev) => {
      if (!(cardKey in prev)) return prev
      const next = { ...prev }
      delete next[cardKey]
      return next
    })
  }, [])

  const commitCard = useCallback(
    async (
      cardKey: string,
      mutator?: (draft: AppSettings) => AppSettings,
      shellToggles?: ShellToggles,
    ) => {
      const current = useAppStore.getState().settings ?? settings
      if (!current) return false
      setSavingCard(cardKey)
      clearCardError(cardKey)
      try {
        const next = mutator ? mutator(structuredClone(current)) : structuredClone(current)
        await saveSettings(next, shellToggles)
        flashSaved(cardKey)
        return true
      } catch (err) {
        setCardError(cardKey, t('settings.saveFailed', { reason: presentRpcError(err) }))
        return false
      } finally {
        setSavingCard((cur) => (cur === cardKey ? null : cur))
      }
    },
    [settings, saveSettings, clearCardError, flashSaved, setCardError, t],
  )

  return (
    <SettingsCtx.Provider
      value={{ savedCard, cardErrors, savingCard, commitCard, flashSaved, setCardError, clearCardError }}
    >
      {children}
    </SettingsCtx.Provider>
  )
}

export function useSettingsContext(): SettingsContextValue {
  const ctx = useContext(SettingsCtx)
  if (!ctx) throw new Error('useSettingsContext must be used inside SettingsProvider')
  return ctx
}
