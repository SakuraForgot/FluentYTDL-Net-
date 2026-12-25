import type { HTMLAttributes, ReactNode } from 'react'
import { GlassCard } from '@/components/liquid-glass'
import { useSkinStore } from '@/stores/useSkinStore'

export interface AppCardProps extends Omit<HTMLAttributes<HTMLDivElement>, 'children' | 'className'> {
  children: ReactNode
  /**
   * 'panel': content surface, a plain CSS sheet in both skins.
   * 'glass': floating chrome (action bars, drawers), real WebGL glass in the Liquid Glass skin. Never use it per list row.
   */
  variant?: 'glass' | 'panel'
  live?: boolean
  className?: string
}

export function AppCard({
  children,
  variant = 'panel',
  live = false,
  className = '',
  ...rest
}: AppCardProps) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (variant === 'panel') {
    return (
      <div className={`app-sheet ${className}`} {...rest}>
        {children}
      </div>
    )
  }

  if (skinMaterial === 'liquid_glass') {
    const corners = /(^|\s)!?rounded-/.test(className) ? '' : 'rounded-[26px]'

    return (
      <GlassCard
        surface="frosted"
        tintAmount={0.8}
        live={live}
        className={`${corners} ${className}`}
        {...rest}
      >
        {children}
      </GlassCard>
    )
  }

  const corners = /(^|\s)!?rounded-/.test(className) ? '' : 'rounded-(--radius-card)'

  return (
    <div
      className={`${corners} border border-[var(--stroke)] bg-[var(--card-solid)] shadow-[var(--shadow-card)] ${className}`}
      {...rest}
    >
      {children}
    </div>
  )
}
