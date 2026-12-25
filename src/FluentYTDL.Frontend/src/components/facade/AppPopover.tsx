import type { ComponentPropsWithoutRef, ReactNode } from 'react'
import {
  Popover,
  PopoverClose,
  PopoverContent,
  PopoverDescription,
  PopoverTitle,
  PopoverTrigger,
} from '@ui-sdk/react/popover'
import {
  GlassPopover,
  GlassPopoverClose,
  GlassPopoverContent,
  GlassPopoverDescription,
  GlassPopoverTitle,
  GlassPopoverTrigger,
} from '@/components/liquid-glass/glass-popover'
import { useSkinStore } from '@/stores/useSkinStore'

export function AppPopover({
  children,
  open,
  onOpenChange,
  from = 'bottom',
}: {
  children: ReactNode
  open?: boolean
  onOpenChange?: (open: boolean) => void
  from?: 'top' | 'bottom'
}) {
  const skinMaterial = useSkinStore((s) => s.material)
  const tempo = useSkinStore((s) => s.tempo)

  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassPopover open={open} onOpenChange={onOpenChange} from={from} tempo={tempo}>
        {children}
      </GlassPopover>
    )
  }

  return (
    <Popover open={open} onOpenChange={onOpenChange}>
      {children}
    </Popover>
  )
}

export function AppPopoverTrigger({
  className = '',
  children,
  ...rest
}: ComponentPropsWithoutRef<typeof GlassPopoverTrigger>) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassPopoverTrigger className={`[--glass-tint:#ffffff] dark:[--glass-tint:#2a3142] ${className}`} {...rest}>
        {children}
      </GlassPopoverTrigger>
    )
  }

  const domRest = { ...rest } as Record<string, unknown>
  delete domRest.over
  delete domRest.tempo
  delete domRest.pull
  delete domRest.tint
  delete domRest.material

  return (
    <PopoverTrigger
      className={`inline-flex h-8 cursor-pointer items-center justify-center gap-2 rounded-(--radius-control) border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] px-3.5 text-[14px] text-[var(--text-1)] transition-[background-color,color,opacity] duration-[83ms] ease-linear hover:bg-[var(--control-hover)] active:bg-[var(--control-pressed)] active:text-[var(--text-2)] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 ${className}`}
      {...(domRest as ComponentPropsWithoutRef<typeof PopoverTrigger>)}
    >
      {children}
    </PopoverTrigger>
  )
}

export function AppPopoverContent({
  className = '',
  children,
  side = 'bottom',
  align = 'center',
  sideOffset = 6,
  ...rest
}: ComponentPropsWithoutRef<typeof GlassPopoverContent>) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassPopoverContent side={side} align={align} sideOffset={sideOffset} className={className} {...rest}>
        {children}
      </GlassPopoverContent>
    )
  }

  const domRest = { ...rest } as Record<string, unknown>
  delete domRest.over
  delete domRest.tempo
  delete domRest.pull
  delete domRest.tint
  delete domRest.material

  return (
    <PopoverContent
      side={side}
      align={align}
      sideOffset={sideOffset}
      className={`fluent-flyout-in z-50 rounded-(--radius-overlay) border border-[var(--stroke)] bg-[var(--flyout-bg)] text-[var(--text-1)] shadow-[var(--shadow-flyout)] outline-none transition-opacity duration-150 ease-[cubic-bezier(0,0,0,1)] data-[ending-style]:opacity-0 ${className}`}
      {...(domRest as ComponentPropsWithoutRef<typeof PopoverContent>)}
    >
      {children}
    </PopoverContent>
  )
}

export function AppPopoverTitle({
  className = '',
  ...rest
}: ComponentPropsWithoutRef<typeof GlassPopoverTitle>) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') {
    return <GlassPopoverTitle className={className} {...rest} />
  }
  return <PopoverTitle className={`text-[15px] font-semibold text-[var(--text-1)] ${className}`} {...(rest as ComponentPropsWithoutRef<typeof PopoverTitle>)} />
}

export function AppPopoverDescription({
  className = '',
  ...rest
}: ComponentPropsWithoutRef<typeof GlassPopoverDescription>) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') {
    return <GlassPopoverDescription className={className} {...rest} />
  }
  return <PopoverDescription className={`text-[14px] text-[var(--text-2)] ${className}`} {...(rest as ComponentPropsWithoutRef<typeof PopoverDescription>)} />
}

export function AppPopoverClose({
  variant,
  className = '',
  ...rest
}: ComponentPropsWithoutRef<typeof GlassPopoverClose>) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') {
    return <GlassPopoverClose variant={variant} className={className} {...rest} />
  }

  const toneClass =
    variant === 'solid'
      ? 'border-transparent border-b-black/15 dark:border-b-white/20 bg-[var(--accent)] text-[var(--accent-fg)] hover:bg-[var(--accent-hover)] active:bg-[var(--accent-pressed)] active:opacity-85'
      : 'border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] text-[var(--text-1)] hover:bg-[var(--control-hover)] active:bg-[var(--control-pressed)] active:text-[var(--text-2)]'

  return (
    <PopoverClose
      className={`inline-flex h-8 cursor-pointer items-center justify-center rounded-(--radius-control) border px-3.5 text-[14px] transition-[background-color,color,opacity] duration-[83ms] ease-linear focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] ${toneClass} ${className}`}
      {...(rest as ComponentPropsWithoutRef<typeof PopoverClose>)}
    />
  )
}
