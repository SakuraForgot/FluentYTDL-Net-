import { create } from 'zustand'
import {
  ACCOUNTS_CHANGED_PUSH_TOPIC,
  TOOLCHAIN_PROGRESS_PUSH_TOPIC,
  SYSTEM_ACCENT_PUSH_TOPIC,
  type AccountAuthStatus,
  type AccountPlatformKind,
  type AppBackdropKind,
  type AppBootstrapSnapshot,
  type AppSettings,
  type AppThemeMode,
  type CustomArgsValidationResult,
  type ExternalUrlNotificationPayload,
  type GatekeeperStatusDto,
  type GlobalDefaultsConfig,
  type NotificationRecord,
  type PotDiagnosticStatus,
  type SystemAppearancePayload,
  type ToolDownloadProgressPayload,
  type ToolStatusRecord,
  type TraceLogEntry,
  type UpdateSettingsRequest,
  type UpdateSettingsResponse,
  type WindowStatePayload,
} from '../contracts/generated'
import { invokeCommand, isWebViewHost, onHostPush } from '../services/hostBridge'
import { detectSystemLang, setLang, type UiLang } from '../i18n'
import { applyAppearance, changeAppearance, resolveIsDark } from '../presentation/theme'
import { registerSkinPersistHandler, useSkinStore } from './useSkinStore'
import { useTasksStore } from './useTasksStore'

export type NavTab = 'workbench' | 'tasks' | 'inspector' | 'settings'
export type SettingsSection = 'general' | 'download' | 'subs' | 'account' | 'network' | 'components' | 'diag' | 'dev'

export const TAB_ORDER: readonly NavTab[] = ['workbench', 'tasks', 'inspector', 'settings']
export const SECTION_ORDER: readonly SettingsSection[] = ['general', 'download', 'subs', 'account', 'network', 'components', 'diag', 'dev']

const NOTIF_CLEARED_KEY = 'fytdl.notifClearedId'
const RATE_LIMIT_COOLDOWN_SEC = 300

function readStoredClearedId(): number {
  if (typeof localStorage === 'undefined') return 0
  const n = Number(localStorage.getItem(NOTIF_CLEARED_KEY) || '0')
  return Number.isFinite(n) ? n : 0
}

export function resolveEffectiveLang(settings: AppSettings | null): UiLang {
  const mode = settings?.language ?? 'auto'
  if (mode === 'zh-CN') return 'zh-CN'
  if (mode === 'en-US') return 'en-US'
  return detectSystemLang()
}

let pushListenersBound = false
let mediaBound = false
let rateLimitTimer: number | null = null
let fallbackTripMs = 0
let presetSyncListener: ((next: GlobalDefaultsConfig, prev: GlobalDefaultsConfig | null) => void) | null = null

export function registerPresetDefaultsSync(
  fn: (next: GlobalDefaultsConfig, prev: GlobalDefaultsConfig | null) => void,
): void {
  presetSyncListener = fn
}

export interface AppState {
  ready: boolean
  hostConnected: boolean
  appVersion: string
  appRoot: string
  dataRoot: string
  defaultDownloadDir: string
  windowRoute: string
  isWindowMaximized: boolean
  isWindowActive: boolean

  activeTab: NavTab
  navDir: 'forward' | 'backward'
  settingsSection: SettingsSection
  paneDir: 'down' | 'up'
  notificationDrawerOpen: boolean
  welcomeWizardOpen: boolean

  settings: AppSettings | null
  customArgsValidation: CustomArgsValidationResult | null
  youtubeAuth: AccountAuthStatus | null
  xAuth: AccountAuthStatus | null
  gatekeeper: GatekeeperStatusDto
  rateLimitRemainingSec: number
  rateLimitDismissedForTrip: string | null
  tools: ToolStatusRecord[]
  /** A yt-dlp core that is being downloaded right now, asked for by the user or by a task. */
  coreDownload: ToolDownloadProgressPayload | null
  potStatus: PotDiagnosticStatus | null
  notifications: NotificationRecord[]
  dismissedNotifBeforeId: number
  logs: TraceLogEntry[]

  desktopShortcutExists: boolean
  startMenuShortcutExists: boolean
  toolsInUserPath: boolean

  systemAccentColor: string | null
  systemPrefersDark: boolean

  clipboardPrompt: ExternalUrlNotificationPayload | null
  pendingExternalUrl: string | null
  pendingInspectFile: string | null

  /** The sign-in window is in front of the app. */
  signInOpen: boolean
  setSignInOpen: (open: boolean) => void
  /** Opens the cookie import in the account settings; `profileId` updates that account. */
  cookieImportRequest: { platform: AccountPlatformKind; profileId: string | null } | null
  requestCookieImport: (platform: AccountPlatformKind, profileId?: string | null) => void
  clearCookieImportRequest: () => void
  navigateTo: (tab: NavTab, section?: SettingsSection) => void
  setSettingsSection: (section: SettingsSection) => void
  setNotificationDrawerOpen: (open: boolean) => void
  setWelcomeWizardOpen: (open: boolean) => void
  setPendingExternalUrl: (url: string | null) => void
  setPendingInspectFile: (path: string | null) => void
  syncAppearance: (s?: AppSettings | null) => void
  bootstrap: () => Promise<void>
  saveSettings: (
    nextSettings: AppSettings,
    shellToggles?: {
      desktopShortcutEnabled?: boolean | null
      startMenuShortcutEnabled?: boolean | null
      toolsInUserPath?: boolean | null
    },
  ) => Promise<UpdateSettingsResponse | null>
  toggleTheme: () => Promise<void>
  toggleLanguage: () => Promise<void>
  completeWelcomeWizard: () => Promise<void>
  resumeGatekeeper: () => Promise<void>
  dismissRateLimitBanner: () => void
  markAllNotificationsRead: () => Promise<void>
  clearNotifications: () => Promise<void>
  /** Sends a command that changes the settings, and shows the result. */
  runSettingsCommand: (command: string, payload: unknown) => Promise<UpdateSettingsResponse>
  refreshTools: () => Promise<void>
  updateAuthStatus: (platform: AccountPlatformKind, status: AccountAuthStatus) => void
  openInspectorForFile: (path: string) => void
  dismissClipboardPrompt: () => void
}

function stopRateLimitTimer(): void {
  if (rateLimitTimer !== null) {
    window.clearInterval(rateLimitTimer)
    rateLimitTimer = null
  }
}

function syncRateLimitWatcher(gatekeeper: GatekeeperStatusDto): void {
  stopRateLimitTimer()
  // Only YouTube's rate limit passes with time.
  if (!gatekeeper.pausedByRateLimit || gatekeeper.reasonCode === 'quality_restricted') {
    useAppStore.setState({ rateLimitRemainingSec: 0, rateLimitDismissedForTrip: null })
    return
  }
  fallbackTripMs = Date.now()
  const compute = () => {
    const parsed = gatekeeper.trippedAtUtc ? Date.parse(gatekeeper.trippedAtUtc) : Number.NaN
    const startMs = Number.isFinite(parsed) ? parsed : fallbackTripMs
    return Math.max(0, RATE_LIMIT_COOLDOWN_SEC - Math.floor((Date.now() - startMs) / 1000))
  }
  useAppStore.setState({ rateLimitRemainingSec: compute() })
  if (typeof window !== 'undefined') {
    rateLimitTimer = window.setInterval(() => {
      const left = compute()
      useAppStore.setState({ rateLimitRemainingSec: left })
      if (left <= 0 && useAppStore.getState().gatekeeper.pausedByRateLimit) {
        stopRateLimitTimer()
        void useAppStore.getState().resumeGatekeeper()
      }
    }, 1000)
  }
}

function bindMediaQueryListener(): void {
  if (mediaBound || typeof window === 'undefined' || typeof window.matchMedia !== 'function') return
  mediaBound = true
  const mql = window.matchMedia('(prefers-color-scheme: dark)')
  mql.addEventListener('change', (ev) => {
    if (!isWebViewHost()) {
      void changeAppearance(
        {
          theme: useAppStore.getState().settings?.theme ?? 'system',
          systemPrefersDark: ev.matches,
          material: useSkinStore.getState().material,
        },
        () => {
          useAppStore.setState({ systemPrefersDark: ev.matches })
          useAppStore.getState().syncAppearance()
        },
      )
    }
  })
}

export const useAppStore = create<AppState>((set, get) => ({
  ready: false,
  hostConnected: false,
  appVersion: '4.0.0',
  appRoot: '',
  dataRoot: '',
  defaultDownloadDir: '',
  windowRoute: 'main',
  isWindowMaximized: false,
  isWindowActive: true,

  activeTab: 'workbench',
  navDir: 'forward',
  settingsSection: 'general',
  paneDir: 'down',
  notificationDrawerOpen: false,
  welcomeWizardOpen: false,
  signInOpen: false,
  cookieImportRequest: null,

  settings: null,
  customArgsValidation: null,
  youtubeAuth: null,
  xAuth: null,
  gatekeeper: {
    pausedByRateLimit: false,
    reasonCode: null,
    trippedAtUtc: null,
  },
  rateLimitRemainingSec: 0,
  rateLimitDismissedForTrip: null,
  tools: [],
  coreDownload: null,
  potStatus: null,
  notifications: [],
  dismissedNotifBeforeId: readStoredClearedId(),
  logs: [],

  desktopShortcutExists: false,
  startMenuShortcutExists: false,
  toolsInUserPath: false,

  systemAccentColor: null,
  systemPrefersDark:
    typeof window !== 'undefined' && typeof window.matchMedia === 'function'
      ? window.matchMedia('(prefers-color-scheme: dark)').matches
      : false,

  clipboardPrompt: null,
  pendingExternalUrl: null,
  pendingInspectFile: null,

  navigateTo: (tab, section) => {
    const prev = get().activeTab
    const prevIdx = TAB_ORDER.indexOf(prev)
    const nextIdx = TAB_ORDER.indexOf(tab)
    const navDir = nextIdx >= prevIdx ? 'forward' : 'backward'
    if (section) {
      const prevSecIdx = SECTION_ORDER.indexOf(get().settingsSection)
      const nextSecIdx = SECTION_ORDER.indexOf(section)
      set({
        activeTab: tab,
        navDir,
        settingsSection: section,
        paneDir: nextSecIdx >= prevSecIdx ? 'down' : 'up',
      })
    } else {
      set({ activeTab: tab, navDir })
    }
  },

  setSettingsSection: (section) => {
    const prevIdx = SECTION_ORDER.indexOf(get().settingsSection)
    const nextIdx = SECTION_ORDER.indexOf(section)
    set({
      settingsSection: section,
      paneDir: nextIdx >= prevIdx ? 'down' : 'up',
    })
  },

  setNotificationDrawerOpen: (notificationDrawerOpen) => set({ notificationDrawerOpen }),
  setSignInOpen: (signInOpen) => set({ signInOpen }),
  requestCookieImport: (platform, profileId = null) => {
    set({ cookieImportRequest: { platform, profileId } })
    get().navigateTo('settings', 'account')
  },
  clearCookieImportRequest: () => set({ cookieImportRequest: null }),
  setWelcomeWizardOpen: (welcomeWizardOpen) => set({ welcomeWizardOpen }),
  setPendingExternalUrl: (pendingExternalUrl) => set({ pendingExternalUrl }),
  setPendingInspectFile: (pendingInspectFile) => set({ pendingInspectFile }),

  syncAppearance: (explicitSettings) => {
    const st = get()
    const s = explicitSettings !== undefined ? explicitSettings : st.settings
    setLang(resolveEffectiveLang(s))
    applyAppearance({
      theme: s?.theme ?? 'system',
      backdrop: (s?.backdrop ?? 'mica') as AppBackdropKind,
      systemPrefersDark: st.systemPrefersDark,
      systemAccentColor: st.systemAccentColor,
      isWebView: isWebViewHost(),
    })
  },

  bootstrap: async () => {
    if (!pushListenersBound) {
      pushListenersBound = true
      bindMediaQueryListener()

      registerSkinPersistHandler((skin) => {
        const cur = get().settings
        if (!cur) return
        if (
          cur.uiMaterial === skin.material &&
          cur.navLayout === skin.navLayout &&
          cur.glassTempo === skin.tempo &&
          cur.ambientMode === skin.ambientMode
        ) {
          return
        }
        void get()
          .saveSettings({
            ...cur,
            uiMaterial: skin.material,
            navLayout: skin.navLayout,
            glassTempo: skin.tempo,
            ambientMode: skin.ambientMode,
          })
          .catch((err) => {
            console.warn('Failed to persist skin settings to host:', err)
          })
      })

      onHostPush<WindowStatePayload>('window.state', (state) => {
        set({ isWindowMaximized: state.isMaximized, isWindowActive: state.isActive })
      })

      onHostPush<AppSettings>('settings.updated', (nextSettings) => {
        const prev = get().settings?.defaultPreset ?? null
        void changeAppearance(
          { theme: nextSettings.theme, systemPrefersDark: get().systemPrefersDark, material: nextSettings.uiMaterial },
          () => {
            set({ settings: nextSettings })
            useSkinStore.getState().hydrateFromSettings(nextSettings)
            get().syncAppearance(nextSettings)
            presetSyncListener?.(nextSettings.defaultPreset, prev)
          },
        )
      })

      onHostPush<SystemAppearancePayload>(SYSTEM_ACCENT_PUSH_TOPIC, (payload) => {
        void changeAppearance(
          {
            theme: get().settings?.theme ?? 'system',
            systemPrefersDark: payload.prefersDark,
            material: useSkinStore.getState().material,
          },
          () => {
            set({ systemAccentColor: payload.accentColor, systemPrefersDark: payload.prefersDark })
            get().syncAppearance()
          },
        )
      })

      onHostPush<AccountAuthStatus>(ACCOUNTS_CHANGED_PUSH_TOPIC, (status) => {
        get().updateAuthStatus(status.platform, status)
      })

      onHostPush<GatekeeperStatusDto>('gatekeeper.changed', (next) => {
        set({ gatekeeper: next })
        syncRateLimitWatcher(next)
      })

      onHostPush('window.show_tasks', () => get().navigateTo('tasks'))
      onHostPush<ToolStatusRecord[]>('toolchain.updated', (list) => {
        set({ tools: [...list], coreDownload: null })
      })

      onHostPush<ToolDownloadProgressPayload>(TOOLCHAIN_PROGRESS_PUSH_TOPIC, (p) => {
        if (p.kind === 'yt_dlp') set({ coreDownload: p })
      })

      onHostPush<PotDiagnosticStatus>('pot.updated', (next) => {
        set({ potStatus: next })
      })

      onHostPush<NotificationRecord[]>('notifications.updated', (list) => {
        set({ notifications: list })
      })

      onHostPush<TraceLogEntry[]>('logs.batch', (batch) => {
        if (!batch || batch.length === 0) return
        const merged = get().logs.concat(batch)
        set({ logs: merged.length > 1500 ? merged.slice(merged.length - 1500) : merged })
      })

      onHostPush<ExternalUrlNotificationPayload>('clipboard.detected', (payload) => {
        if (payload.urls.length > 0) set({ clipboardPrompt: payload })
      })

      onHostPush<ExternalUrlNotificationPayload>('external.url', (payload) => {
        if (payload.urls.length > 0) {
          set({ pendingExternalUrl: payload.urls.join('\n'), activeTab: 'workbench' })
        }
      })

      useTasksStore.getState().bindPushHandlers()
    }

    try {
      const snap = await invokeCommand<undefined, AppBootstrapSnapshot>('app.bootstrap')
      const prevDefaults = get().settings?.defaultPreset ?? null
      set({
        hostConnected: true,
        appVersion: snap.appVersion,
        appRoot: snap.appRoot,
        dataRoot: snap.dataRoot,
        defaultDownloadDir: snap.defaultDownloadDir,
        isWindowMaximized: snap.isWindowMaximized,
        windowRoute: snap.windowRoute,
        settings: snap.settings,
        customArgsValidation: snap.customArgsValidation,
        youtubeAuth: snap.youtubeAuth,
        xAuth: snap.xAuth,
        gatekeeper: snap.gatekeeper,
        tools: [...snap.tools],
        potStatus: snap.potStatus,
        notifications: [...snap.notifications],
        logs: [...snap.recentLogs],
        desktopShortcutExists: snap.desktopShortcutExists,
        startMenuShortcutExists: snap.startMenuShortcutExists,
        toolsInUserPath: snap.toolsInUserPath,
        systemAccentColor: snap.systemAccentColor,
        systemPrefersDark: snap.systemPrefersDark,
        welcomeWizardOpen:
          snap.windowRoute === 'main' && snap.settings.welcomeGuideShownForVersion !== snap.appVersion,
      })

      useTasksStore.getState().setInitialTasks(snap.initialTasks.items)
      useSkinStore.getState().hydrateFromSettings(snap.settings)
      syncRateLimitWatcher(snap.gatekeeper)
      get().syncAppearance(snap.settings)
      presetSyncListener?.(snap.settings.defaultPreset, prevDefaults)
    } catch (err) {
      console.warn('Bootstrap running in offline preview mode:', err)
      get().syncAppearance(null)
    } finally {
      set({ ready: true })
    }
  },

  saveSettings: async (nextSettings, shellToggles) => {
    const req: UpdateSettingsRequest = {
      settings: nextSettings,
      desktopShortcutEnabled: shellToggles?.desktopShortcutEnabled ?? null,
      startMenuShortcutEnabled: shellToggles?.startMenuShortcutEnabled ?? null,
      toolsInUserPath: shellToggles?.toolsInUserPath ?? null,
    }
    return get().runSettingsCommand('settings.update', req)
  },

  runSettingsCommand: async (command, payload) => {
    const prevDefaults = get().settings?.defaultPreset ?? null
    const res = await invokeCommand<unknown, UpdateSettingsResponse>(command, payload)
    await changeAppearance(
      { theme: res.settings.theme, systemPrefersDark: get().systemPrefersDark, material: res.settings.uiMaterial },
      () => {
        set({
          settings: res.settings,
          customArgsValidation: res.customArgsValidation,
          desktopShortcutExists: res.desktopShortcutExists,
          startMenuShortcutExists: res.startMenuShortcutExists,
          toolsInUserPath: res.toolsInUserPath,
        })
        useSkinStore.getState().hydrateFromSettings(res.settings)
        get().syncAppearance(res.settings)
        presetSyncListener?.(res.settings.defaultPreset, prevDefaults)
      },
    )
    return res
  },

  toggleTheme: async () => {
    const st = get()
    if (!st.settings) return
    const dark = resolveIsDark(st.settings.theme, st.systemPrefersDark)
    const nextTheme: AppThemeMode = dark ? 'light' : 'dark'
    await st.saveSettings({ ...st.settings, theme: nextTheme })
  },

  toggleLanguage: async () => {
    const st = get()
    if (!st.settings) return
    const eff = resolveEffectiveLang(st.settings)
    const nextLang = eff === 'zh-CN' ? 'en-US' : 'zh-CN'
    await st.saveSettings({ ...st.settings, language: nextLang })
  },

  completeWelcomeWizard: async () => {
    set({ welcomeWizardOpen: false })
    const st = get()
    if (!st.settings) return
    await st.saveSettings({ ...st.settings, welcomeGuideShownForVersion: st.appVersion })
  },

  resumeGatekeeper: async () => {
    const next = await invokeCommand<undefined, GatekeeperStatusDto>('gatekeeper.resume')
    set({ gatekeeper: next })
    syncRateLimitWatcher(next)
  },

  dismissRateLimitBanner: () => {
    set({ rateLimitDismissedForTrip: get().gatekeeper.trippedAtUtc ?? 'active' })
  },

  markAllNotificationsRead: async () => {
    const notifications = await invokeCommand<undefined, NotificationRecord[]>('notifications.mark_all_read')
    set({ notifications })
  },

  clearNotifications: async () => {
    const st = get()
    const maxId = st.notifications.reduce((acc, n) => Math.max(acc, n.id), st.dismissedNotifBeforeId)
    set({ dismissedNotifBeforeId: maxId })
    if (typeof localStorage !== 'undefined') {
      localStorage.setItem(NOTIF_CLEARED_KEY, String(maxId))
    }
    await st.markAllNotificationsRead()
  },

  refreshTools: async () => {
    const tools = await invokeCommand<undefined, ToolStatusRecord[]>('toolchain.inspect')
    set({ tools })
  },

  updateAuthStatus: (platform, status) => {
    if (platform === 'youtube') set({ youtubeAuth: status })
    else set({ xAuth: status })
  },

  openInspectorForFile: (path) => {
    const prevIdx = TAB_ORDER.indexOf(get().activeTab)
    const nextIdx = TAB_ORDER.indexOf('inspector')
    set({
      pendingInspectFile: path,
      activeTab: 'inspector',
      navDir: nextIdx >= prevIdx ? 'forward' : 'backward',
    })
  },

  dismissClipboardPrompt: () => set({ clipboardPrompt: null }),
}))
