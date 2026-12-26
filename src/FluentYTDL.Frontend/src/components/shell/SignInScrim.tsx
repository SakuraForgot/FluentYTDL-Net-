import { useEffect } from 'react'
import { dimHostChrome } from '@/services/hostBridge'
import { useAppStore } from '@/stores/useAppStore'

const DIM = 0.35

/** Darkens the page while the sign-in window is in front of it, and keeps clicks off. */
export function SignInScrim() {
  const open = useAppStore((s) => s.signInOpen)
  useEffect(() => (open ? dimHostChrome(DIM) : undefined), [open])
  return (
    <div
      aria-hidden="true"
      className={`fixed inset-0 z-[70] bg-black transition-opacity duration-200 ease-[cubic-bezier(0,0,0,1)] ${open ? '' : 'pointer-events-none'}`}
      style={{ opacity: open ? DIM : 0 }}
    />
  )
}
