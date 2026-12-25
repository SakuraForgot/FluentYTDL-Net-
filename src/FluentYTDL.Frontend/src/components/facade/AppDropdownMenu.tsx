import type { ComponentPropsWithoutRef, ReactNode } from 'react'
import { Menu, MenuContent, MenuItem, MenuSeparator, MenuTrigger } from '@ui-sdk/react/menu'
import {
  GlassDropdownMenu,
  GlassDropdownMenuContent,
  GlassDropdownMenuItem,
  GlassDropdownMenuSeparator,
  GlassDropdownMenuTrigger,
} from '@/components/liquid-glass/glass-dropdown-menu'
import { useSkinStore } from '@/stores/useSkinStore'

export function AppDropdownMenu({
  children,
  over,
  from = 'top',
  open,
  onOpenChange,
}: {
  children: ReactNode
  over?: 'center' | 'edge'
  from?: 'top' | 'bottom'
  open?: boolean
  onOpenChange?: (open: boolean) => void
}) {
  const skinMaterial = useSkinStore((s) => s.material)
  const tempo = useSkinStore((s) => s.tempo)

  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassDropdownMenu over={over} from={from} tempo={tempo} open={open} onOpenChange={onOpenChange}>
        {children}
      </GlassDropdownMenu>
    )
  }

  return (
    <Menu open={open} onOpenChange={onOpenChange}>
      {children}
    </Menu>
  )
}

export function AppDropdownMenuTrigger({
  className = '',
  children,
  ...rest
}: ComponentPropsWithoutRef<typeof GlassDropdownMenuTrigger>) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassDropdownMenuTrigger className={className} {...rest}>
        {children}
      </GlassDropdownMenuTrigger>
    )
  }

  const domRest = { ...rest } as Record<string, unknown>
  delete domRest.over
  delete domRest.tempo
  delete domRest.pull
  delete domRest.tint
  delete domRest.material

  return (
    <MenuTrigger
      className={`inline-flex h-8 cursor-pointer items-center justify-center gap-1.5 rounded-[5px] border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] px-3 text-[13px] font-medium text-[var(--text-1)] shadow-[var(--shadow-card)] transition-[background-color,color,opacity] duration-[83ms] ease-linear hover:bg-[var(--control-hover)] active:bg-[var(--control-pressed)] active:text-[var(--text-2)] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 ${className}`}
      {...(domRest as ComponentPropsWithoutRef<typeof MenuTrigger>)}
    >
      {children}
    </MenuTrigger>
  )
}

export function AppDropdownMenuContent({
  className = '',
  children,
  side = 'bottom',
  align = 'start',
  sideOffset = 6,
  ...rest
}: ComponentPropsWithoutRef<typeof GlassDropdownMenuContent>) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassDropdownMenuContent side={side} align={align} sideOffset={sideOffset} className={className} {...rest}>
        {children}
      </GlassDropdownMenuContent>
    )
  }

  const domRest = { ...rest } as Record<string, unknown>
  delete domRest.over
  delete domRest.tempo
  delete domRest.pull
  delete domRest.tint
  delete domRest.material

  return (
    <MenuContent
      side={side}
      align={align}
      sideOffset={sideOffset}
      className={`fluent-flyout-in z-50 min-w-[168px] overflow-hidden rounded-[7px] border border-[var(--stroke-surface)]/40 bg-[var(--flyout-bg)] p-1 text-[var(--text-1)] shadow-[var(--shadow-flyout)] outline-none transition-opacity duration-150 ease-[cubic-bezier(0,0,0,1)] data-[ending-style]:opacity-0 ${className}`}
      {...(domRest as ComponentPropsWithoutRef<typeof MenuContent>)}
    >
      {children}
    </MenuContent>
  )
}

export function AppDropdownMenuItem({
  destructive,
  className = '',
  children,
  ...rest
}: ComponentPropsWithoutRef<typeof GlassDropdownMenuItem>) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassDropdownMenuItem destructive={destructive} className={className} {...rest}>
        {children}
      </GlassDropdownMenuItem>
    )
  }

  return (
    <MenuItem
      destructive={destructive}
      className={`flex h-8 cursor-pointer items-center rounded-[5px] px-2.5 text-[13px] font-medium outline-none transition-colors duration-[83ms] ease-linear hover:bg-[var(--hover)] active:bg-[var(--pressed)] data-[highlighted]:bg-[var(--hover)] data-[disabled]:pointer-events-none data-[disabled]:opacity-40 ${
        destructive ? 'text-[#c42b1c] dark:text-[#ff99a4]' : 'text-[var(--text-1)]'
      } ${className}`}
      {...(rest as ComponentPropsWithoutRef<typeof MenuItem>)}
    >
      {children}
    </MenuItem>
  )
}

export function AppDropdownMenuSeparator({
  className = '',
  ...rest
}: ComponentPropsWithoutRef<typeof GlassDropdownMenuSeparator>) {
  const skinMaterial = useSkinStore((s) => s.material)
  if (skinMaterial === 'liquid_glass') {
    return <GlassDropdownMenuSeparator className={className} {...rest} />
  }
  return <MenuSeparator className={`my-1 h-px bg-[var(--stroke-divider)] ${className}`} {...(rest as ComponentPropsWithoutRef<typeof MenuSeparator>)} />
}
