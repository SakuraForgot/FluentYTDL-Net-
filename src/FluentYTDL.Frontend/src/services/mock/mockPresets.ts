// Stand-in for the preset rules of the desktop host (DownloadPresets.cs), for the browser preview only.
import type { AppSettings, ChangeDownloadPresetRequest } from '../../contracts/generated'

let nextId = 2

/** Stores the current download settings in the preset that is in use. */
export function syncPresets(s: AppSettings): AppSettings {
  return { ...s, presets: (s.presets ?? []).map((p) => (p.id === s.activePresetId ? { ...p, config: s.defaultPreset } : p)) }
}

export function changePresets(s: AppSettings, req: ChangeDownloadPresetRequest): AppSettings {
  const presets = s.presets ?? []
  const use = (id: string | undefined, list = presets): AppSettings => {
    const target = list.find((p) => p.id === id)
    return target ? { ...s, presets: list, activePresetId: target.id, defaultPreset: target.config } : s
  }
  switch (req.action) {
    case 'use':
      return use(req.id ?? undefined)
    case 'add': {
      const id = `preset-${nextId++}`
      return use(id, [...presets, { id, name: (req.name ?? '').trim(), config: s.defaultPreset }])
    }
    case 'rename':
      return { ...s, presets: presets.map((p) => (p.id === req.id ? { ...p, name: (req.name ?? '').trim() } : p)) }
    case 'remove': {
      if (presets.length < 2) return s
      const left = presets.filter((p) => p.id !== req.id)
      return req.id === s.activePresetId ? use(left[0].id, left) : { ...s, presets: left }
    }
  }
}
