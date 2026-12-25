import { useMemo, type HTMLAttributes, type ReactNode } from 'react'
import { GlassCard, type GlassOptics } from '@/components/liquid-glass'
import { useSkinStore } from '@/stores/useSkinStore'

const HERO_GLASS_OPTICS: GlassOptics = {
  bendMode: 'bezel',
  bendDepth: 0.28,
  refraction: 2.0,
  dispersion: 0.52,
  rimShine: 0.3,
  saturation: 1.65,
  borderColor: '#ffffff',
  borderAlpha: 0.64,
  borderWidth: 0.95,
  outlineColor: '#0f172a',
  outlineAlpha: 0.07,
  outlineWidth: 0.5,
  dark: {
    tint: 0.58,
    tintColor: '#151a26',
    borderColor: '#ffffff',
    borderAlpha: 0.14,
    outlineColor: '#000000',
    outlineAlpha: 0.28,
  },
}

export interface AppCardProps extends Omit<HTMLAttributes<HTMLDivElement>, 'children' | 'className'> {
  children: ReactNode
  /**
   * 'panel': content surface, a plain CSS sheet in both skins.
   * 'glass': floating chrome (action bars, drawers), real WebGL glass in the Liquid Glass skin. Never use it per list row.
   */
  variant?: 'glass' | 'panel'
  material?: 'clear' | 'tinted'
  blur?: number
  tint?: number
  live?: boolean
  optics?: GlassOptics
  className?: string
}

export function AppCard({
  children,
  variant = 'panel',
  material = 'clear',
  blur,
  tint,
  live = false,
  optics,
  className = '',
  ...rest
}: AppCardProps) {
  const skinMaterial = useSkinStore((s) => s.material)
  const mergedOptics = useMemo<GlassOptics>(
    () => ({
      ...HERO_GLASS_OPTICS,
      ...optics,
      dark: {
        ...HERO_GLASS_OPTICS.dark,
        ...optics?.dark,
      },
    }),
    [optics],
  )

  if (variant === 'panel') {
    return (
      <div className={`app-sheet ${className}`} {...rest}>
        {children}
      </div>
    )
  }

  if (skinMaterial === 'liquid_glass') {
    const corners = /(^|\s)!?rounded-/.test(className) ? '' : 'rounded-3xl'
    const resolvedBlur = blur ?? 9
    const resolvedTint = tint ?? 0.68

    return (
      <GlassCard
        material={material}
        blur={resolvedBlur}
        tint={resolvedTint}
        live={live}
        optics={mergedOptics}
        className={`${corners} ${className}`}
        {...rest}
      >
        {children}
      </GlassCard>
    )
  }

  const corners = /(^|\s)!?rounded-/.test(className) ? '' : 'rounded-[8px]'

  return (
    <div
      className={`${corners} border border-[var(--stroke)] bg-[var(--card-solid)] shadow-[var(--shadow-card)] ${className}`}
      {...rest}
    >
      {children}
    </div>
  )
}
