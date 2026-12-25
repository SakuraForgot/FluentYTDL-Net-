import type { ReactNode } from 'react'
import { Loader2, ArrowRight } from 'lucide-react'
import { useState } from 'react'
import { AppButton } from './AppButton'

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

  return (
    <AppButton
      variant={material === 'tinted' ? 'accent' : 'clear'}
      size={size}
      disabled={disabled || busy}
      icon={busy ? <Loader2 className="size-4 animate-spin" /> : (icon ?? <ArrowRight className="size-4" />)}
      iconPosition={iconPosition}
      onClick={() => void handleActionClick()}
      className={className}
    >
      {busy ? (pendingLabel ?? children) : children}
    </AppButton>
  )
}
