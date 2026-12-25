import type { ReactNode } from 'react'
import {
  GlassButtonGroup,
  GlassButtonGroupItem,
  GlassButtonGroupSeparator,
  GlassButtonGroupText,
  type GlassButtonGroupItemProps,
  type GlassButtonGroupProps,
} from '@/components/liquid-glass'
import { useSkinStore } from '@/stores/useSkinStore'

export function AppButtonGroup({
  children,
  orientation = 'horizontal',
  size = 'md',
  material = 'clear',
  disabled,
  className = '',
  'aria-label': ariaLabel,
}: {
  children: ReactNode
  orientation?: 'horizontal' | 'vertical'
  size?: 'sm' | 'md' | 'lg'
  material?: 'clear' | 'tinted'
  disabled?: boolean
  className?: string
  'aria-label': string
}) {
  const skinMaterial = useSkinStore((s) => s.material)
  const tempo = useSkinStore((s) => s.tempo)

  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassButtonGroup
        aria-label={ariaLabel}
        orientation={orientation}
        size={size}
        material={material}
        disabled={disabled}
        tempo={tempo}
        className={className}
      >
        {children}
      </GlassButtonGroup>
    )
  }

  return (
    <div
      role="toolbar"
      aria-label={ariaLabel}
      className={`inline-flex shrink-0 ${orientation === 'vertical' ? 'flex-col' : 'items-center'} gap-1 rounded-[7px] border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] p-1 shadow-[var(--shadow-card)] ${className}`}
    >
      {children}
    </div>
  )
}

export function AppButtonGroupItem({
  children,
  reveal,
  asChild,
  className = '',
  ...rest
}: GlassButtonGroupItemProps) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassButtonGroupItem reveal={reveal} asChild={asChild} className={className} {...rest}>
        {children}
      </GlassButtonGroupItem>
    )
  }
  return (
    <button
      type="button"
      aria-label={rest['aria-label'] ?? reveal}
      className={`inline-flex h-7 cursor-pointer items-center justify-center gap-1.5 rounded-[5px] px-2.5 text-xs font-medium text-[var(--text-1)] transition-[background-color,color] duration-[83ms] ease-linear hover:bg-[var(--hover)] active:bg-[var(--pressed)] active:text-[var(--text-2)] focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-[var(--accent)] disabled:opacity-40 ${className}`}
      {...rest}
    >
      {children}
    </button>
  )
}

export function AppButtonGroupSeparator() {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') return <GlassButtonGroupSeparator />
  return <span aria-hidden="true" className="mx-0.5 h-4 w-px bg-[var(--stroke-divider)]" />
}

export function AppButtonGroupText({ children, className = '' }: { children: ReactNode; className?: string }) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') return <GlassButtonGroupText className={className}>{children}</GlassButtonGroupText>
  return <span className={`px-2 text-xs text-[var(--text-2)] ${className}`}>{children}</span>
}
