import { AlertTriangle, Info } from 'lucide-react'
import type { PresentedPlanNote } from '@/presentation/diagnostics'
import { AppButton } from '@/components/facade'

export function AnimatedCheckIndicator({
  checked,
  shape = 'circle',
  isGlass = true,
  size = 'md',
}: {
  checked: boolean
  shape?: 'circle' | 'square'
  isGlass?: boolean
  size?: 'sm' | 'md'
}) {
  const dim = size === 'sm' ? 'size-[18px]' : 'size-5'
  const radius = shape === 'circle' ? 'rounded-full' : 'rounded-[5px]'

  return (
    <span
      aria-hidden="true"
      className={`grid shrink-0 place-items-center border transition-[background-color,border-color,box-shadow,transform] duration-[220ms] ease-[cubic-bezier(0.34,1.56,0.64,1)] motion-reduce:transition-[background-color,border-color] ${dim} ${radius} ${
        isGlass
          ? checked
            ? 'scale-100 border-[#007aff] bg-[#007aff] text-white shadow-[0_2px_6px_rgba(0,122,255,0.32)] dark:border-[#0a84ff] dark:bg-[#0a84ff]'
            : 'scale-95 border-black/22 bg-white/80 text-transparent group-hover:border-[#007aff]/50 dark:border-white/25 dark:bg-white/[0.06] dark:group-hover:border-[#3b9bff]/55'
          : checked
            ? 'scale-100 border-[var(--accent)] bg-[var(--accent)] text-[var(--accent-fg)]'
            : 'scale-95 border-[var(--stroke-surface)] bg-[var(--control-bg)] text-transparent group-hover:border-[var(--text-3)]'
      }`}
    >
      <svg
        aria-hidden="true"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        strokeWidth="2.8"
        strokeLinecap="round"
        strokeLinejoin="round"
        className={`${size === 'sm' ? 'size-3' : 'size-3.5'} transition-[opacity,transform] duration-[190ms] ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-opacity`}
        style={{
          opacity: checked ? 1 : 0,
          transform: checked ? 'scale(1)' : 'scale(0.55)',
        }}
      >
        <path
          d="M5.5 12.5l4.2 4.2L18.5 7.5"
          pathLength={1}
          strokeDasharray={1}
          strokeDashoffset={checked ? 0 : 1}
          className="transition-[stroke-dashoffset] duration-[210ms] ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-none"
        />
      </svg>
    </span>
  )
}

export function SubtitleNotesBanner({
  notes,
  onApplyNoteAction,
  className = '',
}: {
  notes: readonly PresentedPlanNote[]
  onApplyNoteAction?: (actionCode: string) => void
  className?: string
}) {
  if (notes.length === 0) return null

  return (
    <div className={`flex flex-col gap-1.5 ${className}`}>
      {notes.map((n) => {
        const warn = n.severity === 'warning' || n.severity === 'blocked' || n.severity === 'restricted'
        return (
          <div
            key={n.id}
            className={`flex items-center justify-between gap-2.5 rounded-xl border px-3 py-2 text-[12px] ${
              warn
                ? 'border-amber-500/30 bg-amber-500/10 text-[var(--text-1)]'
                : 'border-[#007aff]/25 bg-[#007aff]/[0.08] text-[var(--text-1)] dark:border-[#38a1ff]/30 dark:bg-[#0a84ff]/14'
            }`}
          >
            <div className="flex min-w-0 flex-1 items-start gap-2">
              {warn ? (
                <AlertTriangle className="mt-0.5 size-3.5 shrink-0 text-amber-600 dark:text-amber-400" aria-hidden="true" />
              ) : (
                <Info className="mt-0.5 size-3.5 shrink-0 text-[#007aff] dark:text-[#5cb3ff]" aria-hidden="true" />
              )}
              <div className="min-w-0 leading-relaxed">
                <span className="font-semibold">{n.title}</span>
                {n.body && <span className="text-[var(--text-2)]"> · {n.body}</span>}
              </div>
            </div>
            {n.actionCode && n.actionLabel && onApplyNoteAction && (
              <AppButton
                size="sm"
                variant="subtle"
                onClick={() => onApplyNoteAction(n.actionCode!)}
                className="shrink-0"
              >
                {n.actionLabel}
              </AppButton>
            )}
          </div>
        )
      })}
    </div>
  )
}

export function SelectablePillCheck({
  checked,
  label,
  isGlass = true,
  onToggle,
}: {
  checked: boolean
  label: string
  isGlass?: boolean
  onToggle: () => void
}) {
  return (
    <button
      type="button"
      role="checkbox"
      aria-checked={checked}
      onClick={onToggle}
      className={`group flex h-9 min-w-0 cursor-pointer items-center gap-2 rounded-xl border px-2.5 text-left transition-[background-color,border-color] duration-150 focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-[var(--accent)] ${
        isGlass
          ? checked
            ? 'border-[#007aff]/50 bg-[#eaf3ff]/88 text-[var(--text-1)] dark:border-[#3b9bff]/55 dark:bg-[#0a84ff]/20'
            : 'border-black/[0.07] bg-white/65 text-[var(--text-1)] hover:border-black/[0.13] hover:bg-white/90 dark:border-white/[0.08] dark:bg-white/[0.04] dark:hover:bg-white/[0.08]'
          : checked
            ? 'border-[var(--accent)]/60 bg-[var(--accent-soft)] text-[var(--text-1)]'
            : 'border-[var(--stroke)] bg-[var(--card-solid)] text-[var(--text-1)] hover:bg-[var(--hover)]'
      }`}
    >
      <AnimatedCheckIndicator checked={checked} shape="square" isGlass={isGlass} size="sm" />
      <span className="min-w-0 flex-1 truncate text-[13px] font-medium" title={label}>
        {label}
      </span>
    </button>
  )
}
