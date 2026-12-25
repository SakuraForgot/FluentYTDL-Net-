import { create } from 'zustand'
import { setGlassTempo, type GlassTempo } from '@/components/liquid-glass'
import { COHESION } from '@/components/liquid-glass/engine'
import { crossFade } from '@/presentation/crossFade'
import type {
  AmbientModeKind,
  AppSettings,
  NavLayoutKind,
  UiMaterialKind,
} from '@/contracts/generated'

export type { AmbientModeKind, NavLayoutKind, UiMaterialKind }

export interface PersistedSkin {
  material: UiMaterialKind
  navLayout: NavLayoutKind
  tempo: GlassTempo
  ambientMode: AmbientModeKind
}

const STORAGE_KEY = 'fytdl.react.skin.v1'

const DEFAULTS: PersistedSkin = {
  material: 'fluent',
  navLayout: 'bottom_dock',
  tempo: 'default',
  ambientMode: 'aurora',
}

let skinPersistHandler: ((state: PersistedSkin) => void) | null = null

export function registerSkinPersistHandler(handler: ((state: PersistedSkin) => void) | null): void {
  skinPersistHandler = handler
}

function loadSkin(): PersistedSkin {
  if (typeof localStorage === 'undefined') return { ...DEFAULTS }
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    if (!raw) return { ...DEFAULTS }
    const parsed = JSON.parse(raw) as Partial<PersistedSkin>
    return {
      material: parsed.material === 'liquid_glass' ? 'liquid_glass' : 'fluent',
      navLayout: parsed.navLayout === 'left_rail' ? 'left_rail' : 'bottom_dock',
      tempo: parsed.tempo === 'quick' ? 'quick' : 'default',
      ambientMode:
        parsed.ambientMode === 'cover_adaptive' || parsed.ambientMode === 'minimal'
          ? parsed.ambientMode
          : 'aurora',
    }
  } catch {
    return { ...DEFAULTS }
  }
}

function persistLocal(state: PersistedSkin): void {
  if (typeof localStorage === 'undefined') return
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(state))
  } catch {
    // ignore storage quota errors
  }
}

export interface SkinState extends PersistedSkin {
  activeCoverUrl: string | null
  hydrateFromSettings: (settings: Pick<AppSettings, 'uiMaterial' | 'navLayout' | 'glassTempo' | 'ambientMode'>) => void
  setMaterial: (material: UiMaterialKind) => void
  toggleMaterial: () => void
  setNavLayout: (navLayout: NavLayoutKind) => void
  toggleNavLayout: () => void
  setTempo: (tempo: GlassTempo) => void
  toggleTempo: () => void
  setAmbientMode: (ambientMode: AmbientModeKind) => void
  setActiveCoverUrl: (url: string | null) => void
  reset: () => void
  syncDom: () => void
}

const initial = loadSkin()

function applySkinAttributes(material: UiMaterialKind, tempo: GlassTempo): void {
  COHESION.on = false
  if (typeof document !== 'undefined') {
    document.documentElement.setAttribute('data-material', material === 'liquid_glass' ? 'liquid-glass' : 'fluent')
  }
  setGlassTempo(tempo)
}

applySkinAttributes(initial.material, initial.tempo)

function snapshotSkin(s: PersistedSkin): PersistedSkin {
  return {
    material: s.material,
    navLayout: s.navLayout,
    tempo: s.tempo,
    ambientMode: s.ambientMode,
  }
}

export const useSkinStore = create<SkinState>((set, get) => ({
  ...initial,
  activeCoverUrl: null,

  syncDom: () => {
    const { material, tempo } = get()
    applySkinAttributes(material, tempo)
  },

  hydrateFromSettings: (settings) => {
    const next: PersistedSkin = {
      material: settings.uiMaterial === 'liquid_glass' ? 'liquid_glass' : 'fluent',
      navLayout: settings.navLayout === 'left_rail' ? 'left_rail' : 'bottom_dock',
      tempo: settings.glassTempo === 'quick' ? 'quick' : 'default',
      ambientMode:
        settings.ambientMode === 'cover_adaptive' || settings.ambientMode === 'minimal'
          ? settings.ambientMode
          : 'aurora',
    }
    set(next)
    persistLocal(next)
    applySkinAttributes(next.material, next.tempo)
  },

  setMaterial: (material) => {
    if (material === get().material) return
    void crossFade(true, () => {
      set({ material })
      const snap = snapshotSkin(get())
      persistLocal(snap)
      applySkinAttributes(snap.material, snap.tempo)
      skinPersistHandler?.(snap)
    })
  },

  toggleMaterial: () => {
    const next = get().material === 'liquid_glass' ? 'fluent' : 'liquid_glass'
    get().setMaterial(next)
  },

  setNavLayout: (navLayout) => {
    set({ navLayout })
    const snap = snapshotSkin(get())
    persistLocal(snap)
    skinPersistHandler?.(snap)
  },

  toggleNavLayout: () => {
    const next = get().navLayout === 'bottom_dock' ? 'left_rail' : 'bottom_dock'
    get().setNavLayout(next)
  },

  setTempo: (tempo) => {
    set({ tempo })
    const snap = snapshotSkin(get())
    persistLocal(snap)
    applySkinAttributes(snap.material, snap.tempo)
    skinPersistHandler?.(snap)
  },

  toggleTempo: () => {
    const next = get().tempo === 'quick' ? 'default' : 'quick'
    get().setTempo(next)
  },

  setAmbientMode: (ambientMode) => {
    set({ ambientMode })
    const snap = snapshotSkin(get())
    persistLocal(snap)
    skinPersistHandler?.(snap)
  },

  setActiveCoverUrl: (activeCoverUrl) => set({ activeCoverUrl }),

  reset: () => {
    const snap = { ...DEFAULTS }
    set(snap)
    persistLocal(snap)
    applySkinAttributes(snap.material, snap.tempo)
    skinPersistHandler?.(snap)
  },
}))
