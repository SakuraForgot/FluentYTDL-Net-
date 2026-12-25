import type { ComponentProps, ReactNode } from 'react'

/** A toolbar of related actions. Quiet in both skins: the buttons show a surface only on hover. */
export function AppButtonGroup({
  children,
  className = '',
  'aria-label': ariaLabel,
}: {
  children: ReactNode
  className?: string
  'aria-label': string
}) {
  return (
    <div role="toolbar" aria-label={ariaLabel} className={`inline-flex shrink-0 items-center gap-1 ${className}`}>
      {children}
    </div>
  )
}

export function AppButtonGroupItem({ children, className = '', ...rest }: ComponentProps<'button'>) {
  return (
    <button
      type="button"
      className={`app-toolbar-item inline-flex h-8 cursor-pointer items-center justify-center gap-2 rounded-(--radius-control) px-3 text-[14px] text-[var(--text-1)] transition-[background-color,color] duration-[83ms] ease-linear hover:bg-[var(--hover)] active:text-[var(--text-2)] focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-[var(--accent)] disabled:opacity-40 ${className}`}
      {...rest}
    >
      {children}
    </button>
  )
}

export function AppButtonGroupSeparator() {
  return <span aria-hidden="true" className="mx-0.5 h-4 w-px bg-[var(--divider)]" />
}

export function AppButtonGroupText({ children, className = '' }: { children: ReactNode; className?: string }) {
  return <span className={`px-2 text-[12px] text-[var(--text-2)] ${className}`}>{children}</span>
}
