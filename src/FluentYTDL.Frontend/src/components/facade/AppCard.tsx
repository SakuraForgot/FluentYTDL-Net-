import { useMemo, type HTMLAttributes, type ReactNode } from 'react'
import { GlassCard, type GlassOptics } from '@/components/liquid-glass'
import { useSkinStore } from '@/stores/useSkinStore'

const HERO_GLASS_OPTICS: GlassOptics = {
  bendMode: 'bezel',
  bendDepth: 0.28,
  refraction: 2.0,
  dispersion: 0.52,
  rimShine: 0.86,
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
    borderAlpha: 0.36,
    outlineColor: '#000000',
    outlineAlpha: 0.28,
  },
}

const PANEL_GLASS_OPTICS: GlassOptics = {
  bendMode: 'bezel',
  bendDepth: 0.22,
  refraction: 1.65,
  dispersion: 0.38,
  rimShine: 0.74,
  saturation: 1.55,
  borderColor: '#ffffff',
  borderAlpha: 0.56,
  borderWidth: 0.85,
  outlineColor: '#0f172a',
  outlineAlpha: 0.06,
  outlineWidth: 0.5,
  dark: {
    tint: 0.54,
    tintColor: '#171d2b',
    borderColor: '#ffffff',
    borderAlpha: 0.28,
    outlineColor: '#000000',
    outlineAlpha: 0.24,
  },
}

export interface AppCardProps extends Omit<HTMLAttributes<HTMLDivElement>, 'children' | 'className'> {
  children: ReactNode
  /** In Liquid Glass mode both 'glass' (hero/floating) and 'panel' (content cards) render beveled WebGL2 GlassCard. */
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
  const baseOptics = variant === 'glass' ? HERO_GLASS_OPTICS : PANEL_GLASS_OPTICS
  const mergedOptics = useMemo<GlassOptics>(
    () => ({
      ...baseOptics,
      ...optics,
      dark: {
        ...baseOptics.dark,
        ...optics?.dark,
      },
    }),
    [baseOptics, optics],
  )

  if (skinMaterial === 'liquid_glass') {
    const corners = /(^|\s)!?rounded-/.test(className) ? '' : variant === 'glass' ? 'rounded-3xl' : 'rounded-2xl'
    const resolvedBlur = blur ?? (variant === 'glass' ? 9 : 6)
    const resolvedTint = tint ?? (variant === 'glass' ? 0.68 : 0.74)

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

  const corners = /(^|\s)!?rounded-/.test(className) ? '' : 'rounded-[7px]'

  return (
    <div
      className={`${corners} border border-[var(--stroke)] bg-[var(--card-solid)] shadow-[var(--shadow-card)] ${className}`}
      {...rest}
    >
      {children}
    </div>
  )
}
