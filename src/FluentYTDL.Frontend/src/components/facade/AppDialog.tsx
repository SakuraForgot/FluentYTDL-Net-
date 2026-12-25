import { createContext, useContext, useEffect, type ComponentPropsWithoutRef, type ReactNode } from 'react'
import {
  AlertDialog,
  AlertDialogBackdrop,
  AlertDialogClose,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogTitle,
} from '@ui-sdk/react/alert-dialog'
import {
  Dialog,
  DialogBackdrop,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogTitle,
} from '@ui-sdk/react/dialog'
import {
  GlassDialog,
  GlassDialogClose,
  GlassDialogContent,
  GlassDialogDescription,
  GlassDialogFooter,
  GlassDialogIcon,
  GlassDialogTitle,
} from '@/components/liquid-glass/glass-dialog'
import { dimHostChrome } from '@/services/hostBridge'
import { useSkinStore } from '@/stores/useSkinStore'

const FluentDialogModeContext = createContext<'dialog' | 'alert' | null>(null)

export interface AppDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  title: ReactNode
  description?: ReactNode
  icon?: ReactNode
  alert?: boolean
  className?: string
  children?: ReactNode
  footer?: ReactNode
}

export function AppDialog({
  open,
  onOpenChange,
  title,
  description,
  icon,
  alert = false,
  className = '',
  children,
  footer,
}: AppDialogProps) {
  const skinMaterial = useSkinStore((s) => s.material)

  // The same amounts as the backdrops below: the kit's own dim, and Fluent's bg-black/35.
  const dim = skinMaterial === 'liquid_glass' ? 0.3 : 0.35
  useEffect(() => (open ? dimHostChrome(dim) : undefined), [open, dim])

  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassDialog alert={alert} open={open} onOpenChange={onOpenChange}>
        <GlassDialogContent className={className}>
          {icon && <GlassDialogIcon>{icon}</GlassDialogIcon>}
          <GlassDialogTitle>{title}</GlassDialogTitle>
          {description && <GlassDialogDescription>{description}</GlassDialogDescription>}
          {children && <div className="min-h-0 overflow-y-auto">{children}</div>}
          {footer && <GlassDialogFooter>{footer}</GlassDialogFooter>}
        </GlassDialogContent>
      </GlassDialog>
    )
  }

  const backdropClass =
    'fixed inset-0 z-50 bg-black/35 transition-opacity duration-200 ease-[cubic-bezier(0,0,0,1)] data-[starting-style]:opacity-0 data-[ending-style]:opacity-0'
  const panelClass = `fluent-dialog-in fixed top-1/2 left-1/2 z-50 flex max-h-[86vh] w-[min(460px,calc(100vw-2rem))] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-(--radius-dialog) border border-[var(--stroke-surface)]/45 bg-[var(--dialog-bg)] text-[var(--text-1)] shadow-[var(--shadow-dialog)] outline-none transition-[opacity,scale] duration-200 ease-[cubic-bezier(0,0,0,1)] data-[ending-style]:opacity-0 data-[ending-style]:scale-[0.98] ${className}`

  if (alert) {
    return (
      <FluentDialogModeContext.Provider value="alert">
        <AlertDialog open={open} onOpenChange={onOpenChange}>
          <AlertDialogBackdrop className={backdropClass} />
          <AlertDialogContent className={panelClass}>
            <div className="min-h-0 flex-1 overflow-y-auto p-6">
              {icon && (
                <div className="mb-3 inline-flex size-10 items-center justify-center rounded-(--radius-control) bg-[var(--accent-soft)] text-[var(--accent)]">
                  {icon}
                </div>
              )}
              <AlertDialogTitle className="text-[20px] leading-snug font-semibold text-[var(--text-1)]">
                {title}
              </AlertDialogTitle>
              {description && (
                <AlertDialogDescription className="mt-2 text-[14px] leading-relaxed text-[var(--text-2)]">
                  {description}
                </AlertDialogDescription>
              )}
              {children && <div className="mt-3 text-[14px] text-[var(--text-1)]">{children}</div>}
            </div>
            {footer && (
              <div className="flex flex-wrap items-center justify-end gap-2 border-t border-[var(--stroke)] bg-[var(--dialog-footer-bg)] px-6 py-4">
                {footer}
              </div>
            )}
          </AlertDialogContent>
        </AlertDialog>
      </FluentDialogModeContext.Provider>
    )
  }

  return (
    <FluentDialogModeContext.Provider value="dialog">
      <Dialog open={open} onOpenChange={onOpenChange}>
        <DialogBackdrop className={backdropClass} />
        <DialogContent className={panelClass}>
          <div className="min-h-0 flex-1 overflow-y-auto p-6">
            {icon && (
              <div className="mb-3 inline-flex size-10 items-center justify-center rounded-(--radius-control) bg-[var(--accent-soft)] text-[var(--accent)]">
                {icon}
              </div>
            )}
            <DialogTitle className="text-[20px] leading-snug font-semibold text-[var(--text-1)]">
              {title}
            </DialogTitle>
            {description && (
              <DialogDescription className="mt-2 text-[14px] leading-relaxed text-[var(--text-2)]">
                {description}
              </DialogDescription>
            )}
            {children && <div className="mt-3 text-[14px] text-[var(--text-1)]">{children}</div>}
          </div>
          {footer && (
            <div className="flex flex-wrap items-center justify-end gap-2 border-t border-[var(--stroke)] bg-[var(--dialog-footer-bg)] px-6 py-4">
              {footer}
            </div>
          )}
        </DialogContent>
      </Dialog>
    </FluentDialogModeContext.Provider>
  )
}

export type AppDialogCloseProps = ComponentPropsWithoutRef<typeof GlassDialogClose>

export function AppDialogClose({ variant, className = '', ...rest }: AppDialogCloseProps) {
  const skinMaterial = useSkinStore((s) => s.material)
  const dialogMode = useContext(FluentDialogModeContext)

  if (skinMaterial === 'liquid_glass') {
    return <GlassDialogClose variant={variant} className={className} {...rest} />
  }

  const toneClass =
    variant === 'solid'
      ? 'border-transparent border-b-black/15 dark:border-b-white/20 bg-[var(--accent)] text-[var(--accent-fg)] hover:bg-[var(--accent-hover)] active:bg-[var(--accent-pressed)] active:opacity-85'
      : 'border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] bg-[var(--control-bg)] text-[var(--text-1)] shadow-[var(--shadow-card)] hover:bg-[var(--control-hover)] active:bg-[var(--control-pressed)] active:text-[var(--text-2)]'

  const closeClass = `inline-flex h-8 min-w-[84px] cursor-pointer items-center justify-center rounded-(--radius-control) border px-4 text-[14px] font-medium transition-[background-color,color,opacity] duration-[83ms] ease-linear focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] ${toneClass} ${className}`

  if (dialogMode === 'alert') {
    return <AlertDialogClose className={closeClass} {...(rest as ComponentPropsWithoutRef<typeof AlertDialogClose>)} />
  }

  return <DialogClose className={closeClass} {...(rest as ComponentPropsWithoutRef<typeof DialogClose>)} />
}
