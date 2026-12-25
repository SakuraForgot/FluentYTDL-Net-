import type { ComponentProps, ReactNode } from 'react'
import { GlassButton, type GlassButtonProps } from '@/components/liquid-glass'
import { useSkinStore } from '@/stores/useSkinStore'

export interface AppButtonProps extends Omit<ComponentProps<'button'>, 'children' | 'className'> {
  children?: ReactNode
  variant?: 'clear' | 'accent' | 'subtle' | 'danger' | 'tinted'
  size?: 'sm' | 'md' | 'lg'
  icon?: ReactNode
  iconPosition?: 'start' | 'end'
  pull?: boolean
  loading?: boolean
  block?: boolean
  className?: string
}

const WINUI_SIZES = {
  sm: 'h-7 px-3 text-xs gap-1.5',
  md: 'h-8 px-3.5 text-[13px] gap-2',
  lg: 'h-10 px-5 text-sm gap-2',
}

const GLASS_SUBTLE_SIZES = {
  sm: 'h-8 gap-1.5 px-3.5 text-[13px] [&_svg]:size-3.5',
  md: 'h-10 gap-2 px-4 text-sm [&_svg]:size-4',
  lg: 'h-12 gap-2 px-5 text-[15px] [&_svg]:size-[18px]',
}

export function AppButton({
  children,
  variant = 'clear',
  size = 'md',
  icon,
  iconPosition = 'start',
  pull = true,
  loading = false,
  block = false,
  disabled,
  className = '',
  type = 'button',
  ...rest
}: AppButtonProps) {
  const skinMaterial = useSkinStore((s) => s.material)
  const tempo = useSkinStore((s) => s.tempo)

  if (skinMaterial === 'liquid_glass') {
    if (variant === 'subtle') {
      return (
        <button
          type={type}
          disabled={disabled || loading}
          className={`inline-flex shrink-0 cursor-pointer items-center justify-center rounded-full border border-black/[0.08] bg-white/75 font-medium whitespace-nowrap text-[var(--text-1)] shadow-[0_1px_2px_rgba(15,23,42,0.04),inset_0_1px_0_rgba(255,255,255,0.80)] transition-[background-color,border-color,transform,opacity] duration-150 select-none hover:border-black/[0.14] hover:bg-white/95 active:scale-[0.97] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[#007aff] disabled:cursor-not-allowed disabled:opacity-40 dark:border-white/[0.12] dark:bg-white/[0.09] dark:shadow-none dark:hover:bg-white/[0.15] [&_svg]:shrink-0 ${GLASS_SUBTLE_SIZES[size]} ${block ? 'w-full' : ''} ${className}`}
          {...rest}
        >
          {icon && iconPosition === 'start' && icon}
          {children}
          {icon && iconPosition === 'end' && icon}
        </button>
      )
    }

    const isTintedAccent = variant === 'accent'
    const isDanger = variant === 'danger'
    const glassMaterial: GlassButtonProps['material'] =
      isTintedAccent || variant === 'tinted' ? 'tinted' : 'clear'
    const tintClass = isTintedAccent
      ? 'bg-[#007aff] dark:bg-[#0a84ff] text-white'
      : isDanger
        ? 'bg-rose-500/12 text-rose-600 dark:text-rose-400'
        : '[--glass-tint:#ffffff] dark:[--glass-tint:#1e2433]'

    return (
      <GlassButton
        type={type}
        material={glassMaterial}
        size={size}
        icon={icon}
        iconPosition={iconPosition}
        pull={pull}
        tempo={tempo}
        tint={isTintedAccent || variant === 'tinted' ? undefined : 0.78}
        disabled={disabled || loading}
        className={`font-medium! tracking-[0.01em] ${block ? 'w-full' : ''} ${tintClass} ${className}`}
        {...(rest as Omit<GlassButtonProps, 'children' | 'material' | 'size'>)}
      >
        {children}
      </GlassButton>
    )
  }

  const toneClass =
    variant === 'accent'
      ? 'bg-[var(--accent)] text-[var(--accent-fg)] border-transparent border-b-black/15 dark:border-b-white/20 hover:bg-[var(--accent-hover)] active:bg-[var(--accent-pressed)] active:opacity-85'
      : variant === 'tinted'
        ? 'bg-[var(--accent-soft)] text-[var(--accent-text)] border-[var(--stroke-control-rest)] hover:bg-[var(--hover)] active:opacity-80'
        : variant === 'danger'
          ? 'bg-[var(--critical-bg)] text-[var(--critical)] border-transparent hover:brightness-95 active:opacity-80'
          : variant === 'subtle'
            ? 'bg-transparent border-transparent text-[var(--text-1)] hover:bg-[var(--hover)] active:bg-[var(--pressed)] active:text-[var(--text-2)]'
            : 'bg-[var(--control-bg)] text-[var(--text-1)] border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] shadow-[var(--shadow-card)] hover:bg-[var(--control-hover)] active:bg-[var(--control-pressed)] active:border-b-[var(--stroke-control-rest)] active:text-[var(--text-2)]'

  return (
    <button
      type={type}
      disabled={disabled || loading}
      className={`inline-flex shrink-0 cursor-pointer items-center justify-center rounded-[5px] border font-medium whitespace-nowrap transition-[background-color,border-color,color,opacity] duration-[83ms] ease-linear focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 ${WINUI_SIZES[size]} ${toneClass} ${block ? 'w-full' : ''} ${className}`}
      {...rest}
    >
      {icon && iconPosition === 'start' && icon}
      {children}
      {icon && iconPosition === 'end' && icon}
    </button>
  )
}
