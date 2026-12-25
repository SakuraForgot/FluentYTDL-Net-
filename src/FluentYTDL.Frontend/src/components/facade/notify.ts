import { toast } from '@/components/liquid-glass/glass-toast'

export type ToastTone = 'info' | 'success' | 'caution' | 'critical'

export function showToast(
  message: string,
  tone: ToastTone = 'info',
  opts?: { description?: string; actionLabel?: string; onAction?: () => void },
): void {
  let title = message
  let description = opts?.description
  if (!description) {
    const match = /^([^：:\n]{2,28}?)[：:]\s*(.+)$/.exec(message)
    if (match && (/[\\/]/.test(match[2]) || match[2].length > 22)) {
      title = match[1].trim()
      description = match[2].trim()
    }
  }
  message = title
  const options =
    description || (opts?.actionLabel && opts?.onAction)
      ? {
          description,
          action:
            opts?.actionLabel && opts?.onAction
              ? { label: opts.actionLabel, onAction: opts.onAction }
              : undefined,
        }
      : undefined

  switch (tone) {
    case 'success':
      toast.success(message, options)
      break
    case 'caution':
      toast.warning(message, options)
      break
    case 'critical':
      toast.error(message, options)
      break
    default:
      toast.info(message, options)
      break
  }
}
