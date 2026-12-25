import { createContext, useContext, type ComponentPropsWithoutRef, type ReactNode } from 'react'
import { Menu, MenuContent, MenuItem, MenuSeparator, MenuTrigger } from '@ui-sdk/react/menu'
import {
  GlassDropdownMenu,
  GlassDropdownMenuContent,
  GlassDropdownMenuItem,
  GlassDropdownMenuSeparator,
  GlassDropdownMenuTrigger,
} from '@/components/liquid-glass/glass-dropdown-menu'
import { useSkinStore } from '@/stores/useSkinStore'

const PlainMenuContext = createContext(false)

/** Real glass grows out of a visible trigger. A `plain` menu (right click) has none, so it is a frosted sheet instead. */
function useGlassMenu(): boolean {
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')
  return !useContext(PlainMenuContext) && isGlass
}

export function AppDropdownMenu({
  children,
  over,
  from = 'top',
  plain = false,
  open,
  onOpenChange,
}: {
  children: ReactNode
  over?: 'center' | 'edge'
  from?: 'top' | 'bottom'
  /** For menus without a visible trigger. */
  plain?: boolean
  open?: boolean
  onOpenChange?: (open: boolean) => void
}) {
  const skinMaterial = useSkinStore((s) => s.material)
  const tempo = useSkinStore((s) => s.tempo)

  if (skinMaterial === 'liquid_glass' && !plain) {
    return (
      <GlassDropdownMenu over={over} from={from} tempo={tempo} open={open} onOpenChange={onOpenChange}>
        {children}
      </GlassDropdownMenu>
    )
  }

  return (
    <PlainMenuContext.Provider value={plain}>
      <Menu open={open} onOpenChange={onOpenChange}>
        {children}
      </Menu>
    </PlainMenuContext.Provider>
  )
}

export function AppDropdownMenuTrigger({
  className = '',
  children,
  ...rest
}: ComponentPropsWithoutRef<typeof GlassDropdownMenuTrigger>) {
  const glassMenu = useGlassMenu()
  if (glassMenu) {
    return (
      <GlassDropdownMenuTrigger className={`[--glass-tint:#ffffff] dark:[--glass-tint:#2a3142] ${className}`} {...rest}>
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
      className={`inline-flex h-8 cursor-pointer items-center justify-center gap-1.5 rounded-(--radius-control) border border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] px-3 text-[14px] text-[var(--text-1)] transition-[background-color,color,opacity] duration-[83ms] ease-linear hover:bg-[var(--control-hover)] active:bg-[var(--control-pressed)] active:text-[var(--text-2)] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 ${className}`}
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
  const glassMenu = useGlassMenu()
  if (glassMenu) {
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
      className={`fluent-flyout-in z-50 min-w-[168px] overflow-hidden app-flyout p-1 text-[var(--text-1)] outline-none transition-opacity duration-150 ease-[cubic-bezier(0,0,0,1)] data-[ending-style]:opacity-0 ${className}`}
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
  const glassMenu = useGlassMenu()
  if (glassMenu) {
    return (
      <GlassDropdownMenuItem destructive={destructive} className={className} {...rest}>
        {children}
      </GlassDropdownMenuItem>
    )
  }

  return (
    <MenuItem
      destructive={destructive}
      className={`app-flyout-item flex h-8 cursor-pointer items-center rounded-(--radius-control) px-2.5 text-[14px] outline-none transition-colors duration-[83ms] ease-linear hover:bg-[var(--hover)] active:bg-[var(--pressed)] data-[highlighted]:bg-[var(--hover)] data-[disabled]:pointer-events-none data-[disabled]:opacity-40 ${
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
  const glassMenu = useGlassMenu()
  if (glassMenu) {
    return <GlassDropdownMenuSeparator className={className} {...rest} />
  }
  return <MenuSeparator className={`my-1 h-px bg-[var(--divider)] ${className}`} {...(rest as ComponentPropsWithoutRef<typeof MenuSeparator>)} />
}
