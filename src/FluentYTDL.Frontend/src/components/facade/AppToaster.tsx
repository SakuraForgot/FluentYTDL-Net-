import {
  Toast,
  ToastAction,
  ToastClose,
  ToastDescription,
  ToastRegion,
  ToastTitle,
  type ToastData,
} from '@ui-sdk/react/toast'
import { AlertTriangle, CheckCircle2, Info, X, XCircle } from 'lucide-react'
import { GlassToaster } from '@/components/liquid-glass/glass-toast'
import { useSkinStore } from '@/stores/useSkinStore'

export interface AppToasterProps {
  side?: 'top' | 'bottom'
  align?: 'start' | 'center' | 'end'
  offset?: number
  labels?: { less: string; clear: string }
}

const TONE_ICON: Record<ToastData['type'], { Icon: typeof Info; colorClass: string; stripeClass: string }> = {
  success: {
    Icon: CheckCircle2,
    colorClass: 'text-[#0f7b0f] dark:text-[#6ccb5f]',
    stripeClass: 'bg-[#0f7b0f] dark:bg-[#6ccb5f]',
  },
  warning: {
    Icon: AlertTriangle,
    colorClass: 'text-[#9d5d00] dark:text-[#fce100]',
    stripeClass: 'bg-[#9d5d00] dark:bg-[#fce100]',
  },
  error: {
    Icon: XCircle,
    colorClass: 'text-[#c42b1c] dark:text-[#ff99a4]',
    stripeClass: 'bg-[#c42b1c] dark:bg-[#ff99a4]',
  },
  info: {
    Icon: Info,
    colorClass: 'text-[var(--accent)]',
    stripeClass: 'bg-[var(--accent)]',
  },
  default: {
    Icon: Info,
    colorClass: 'text-[var(--accent)]',
    stripeClass: 'bg-[var(--accent)]',
  },
  loading: {
    Icon: Info,
    colorClass: 'text-[var(--accent)]',
    stripeClass: 'bg-[var(--accent)]',
  },
}

export function AppToaster({ side = 'bottom', align = 'end', offset = 20, labels }: AppToasterProps) {
  const material = useSkinStore((s) => s.material)

  if (material === 'liquid_glass') {
    return (
      <GlassToaster
        className="fluentytdl-toast-region w-[min(27rem,calc(100vw-2rem))]!"
        side={side}
        align={align}
        offset={offset}
        labels={labels}
      />
    )
  }

  return (
    <ToastRegion
      side={side}
      align={align}
      aria-label="Notifications"
      style={
        side === 'bottom'
          ? {
              bottom: `${offset}px`,
              right: align === 'end' ? '20px' : undefined,
              left: align === 'start' ? '20px' : align === 'center' ? '50%' : undefined,
              transform: align === 'center' ? 'translateX(-50%)' : undefined,
            }
          : {
              top: `${offset}px`,
              right: align === 'end' ? '20px' : undefined,
              left: align === 'start' ? '20px' : align === 'center' ? '50%' : undefined,
              transform: align === 'center' ? 'translateX(-50%)' : undefined,
            }
      }
      className="fluentytdl-toast-region fixed z-50 flex w-[min(27rem,calc(100vw-2rem))] flex-col gap-2 outline-none"
    >
      {(item) => {
        const tone = TONE_ICON[item.type] ?? TONE_ICON.info
        const ToneIcon = tone.Icon
        return (
          <Toast
            key={item.id}
            data-fluent-toast=""
            className="fluent-toast-in pointer-events-auto relative flex w-full items-start gap-3 overflow-hidden rounded-(--radius-overlay) border border-[var(--stroke-surface,var(--stroke))] bg-[var(--flyout-bg,var(--card-solid))] py-3 pr-3 pl-4 text-[var(--text-1)] shadow-[var(--shadow-flyout)] transition-[opacity,transform] duration-200 ease-[cubic-bezier(0,0,0,1)] data-[ending-style]:translate-y-2 data-[ending-style]:opacity-0"
          >
            <span
              aria-hidden="true"
              className={`absolute top-2 bottom-2 left-1 w-[3px] rounded-full ${tone.stripeClass}`}
            />
            <ToneIcon className={`mt-0.5 size-4 shrink-0 ${tone.colorClass}`} aria-hidden="true" />
            <div className="min-w-0 flex-1 space-y-0.5">
              <ToastTitle className="text-[14px] leading-snug font-semibold text-[var(--text-1)] [overflow-wrap:anywhere] break-words" />
              {item.description != null && item.description !== '' && (
                <ToastDescription className="text-[12px] leading-relaxed text-[var(--text-2)] [overflow-wrap:anywhere] break-words" />
              )}
              {item.action && (
                <div className="pt-1.5">
                  <ToastAction className="inline-flex h-7 items-center rounded-(--radius-control) border border-[var(--stroke-control,var(--stroke))] border-b-[var(--stroke-control-bottom,var(--stroke))] bg-[var(--control-bg,var(--surface))] px-2.5 text-[12px] font-medium text-[var(--text-1)] transition-colors duration-[83ms] hover:bg-[var(--control-hover,var(--hover))] active:opacity-75 focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-[var(--accent)]" />
                </div>
              )}
            </div>
            {item.dismissible !== false && (
              <ToastClose
                aria-label={labels?.less ?? 'Close'}
                className="grid size-6 shrink-0 place-items-center rounded-(--radius-item) text-[var(--text-3)] transition-colors duration-[83ms] hover:bg-[var(--hover)] hover:text-[var(--text-1)] active:opacity-70 focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-[var(--accent)]"
              >
                <X className="size-3.5" aria-hidden="true" />
              </ToastClose>
            )}
          </Toast>
        )
      }}
    </ToastRegion>
  )
}
