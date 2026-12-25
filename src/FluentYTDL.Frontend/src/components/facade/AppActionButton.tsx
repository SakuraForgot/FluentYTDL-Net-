import type { ReactNode } from 'react'
import { GlassButton, type GlassActionSweep } from '@/components/liquid-glass'
import { useSkinStore } from '@/stores/useSkinStore'
import { Loader2, ArrowRight } from 'lucide-react'
import { useState } from 'react'

export interface AppActionButtonProps {
  children: ReactNode
  onAction: () => unknown
  onActionError?: (err: unknown) => void
  pendingLabel?: ReactNode
  successLabel?: ReactNode
  errorLabel?: ReactNode
  resetAfter?: number
  resetKey?: unknown
  icon?: ReactNode
  iconPosition?: 'start' | 'end'
  sweep?: boolean | GlassActionSweep
  material?: 'clear' | 'tinted'
  size?: 'sm' | 'md' | 'lg'
  disabled?: boolean
  className?: string
}

export function AppActionButton({
  children,
  onAction,
  onActionError,
  pendingLabel,
  icon,
  iconPosition = 'start',
  material = 'tinted',
  size = 'md',
  disabled = false,
  className = '',
}: AppActionButtonProps) {
  const skinMaterial = useSkinStore((s) => s.material)
  const tempo = useSkinStore((s) => s.tempo)
  const [busy, setBusy] = useState(false)

  async function handleActionClick() {
    if (busy || disabled) return
    setBusy(true)
    try {
      await onAction()
    } catch (e) {
      onActionError?.(e)
    } finally {
      setBusy(false)
    }
  }

  if (skinMaterial === 'liquid_glass') {
    const bgClass =
      material === 'tinted' && !/(^|\s)!?bg-/.test(className)
        ? 'bg-[#007aff] dark:bg-[#0a84ff] text-white'
        : ''

    return (
      <GlassButton
        type="button"
        material={material}
        size={size}
        tempo={tempo}
        pull
        icon={busy ? <Loader2 className="size-4 animate-spin" /> : (icon ?? <ArrowRight className="size-4" />)}
        iconPosition={iconPosition}
        disabled={disabled || busy}
        onClick={() => void handleActionClick()}
        className={`font-semibold! tracking-[0.01em] ${bgClass} ${className}`}
      >
        {busy ? (pendingLabel ?? children) : children}
      </GlassButton>
    )
  }

  const hClass = size === 'lg' ? 'h-10 px-6 text-[14px]' : size === 'sm' ? 'h-[30px] px-3 text-[13px]' : 'h-8 px-4 text-[14px]'
  const actionIcon = busy ? <Loader2 className="size-4 animate-spin" /> : (icon ?? <ArrowRight className="size-4" />)
  return (
    <button
      type="button"
      disabled={disabled || busy}
      onClick={() => void handleActionClick()}
      className={`inline-flex shrink-0 cursor-pointer items-center justify-center gap-2 rounded-[4px] border border-transparent border-b-black/15 bg-[var(--accent)] text-[var(--accent-fg)] transition-[background-color,opacity] duration-[83ms] ease-linear hover:bg-[var(--accent-hover)] active:bg-[var(--accent-pressed)] active:opacity-85 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 dark:border-b-white/20 ${hClass} ${className}`}
    >
      {iconPosition === 'start' && actionIcon}
      <span>{busy ? (pendingLabel ?? children) : children}</span>
      {iconPosition === 'end' && actionIcon}
    </button>
  )
}
