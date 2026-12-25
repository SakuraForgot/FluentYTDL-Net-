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
  sm: 'h-[30px] px-3 text-[13px] gap-1.5',
  md: 'h-8 px-3.5 text-[14px] gap-2',
  lg: 'h-10 px-5 text-[14px] gap-2',
}

const GLASS_CSS_SIZES = {
  sm: 'h-8 gap-1.5 px-3.5 text-[13px] [&_svg]:size-3.5',
  md: 'h-9 gap-2 px-4 text-[14px] [&_svg]:size-4',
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
    // Small neutral buttons are plain CSS: on a light sheet real glass has nothing to refract and turns into a grey ring.
    if (variant === 'subtle' || variant === 'clear') {
      const tone =
        variant === 'clear'
          ? 'border-[var(--pill-border)] bg-[var(--pill-bg)] shadow-[var(--pill-shadow)] hover:bg-[var(--pill-hover)]'
          : 'border-transparent bg-transparent hover:bg-[var(--hover-pill)]'
      return (
        <button
          type={type}
          disabled={disabled || loading}
          className={`inline-flex shrink-0 cursor-pointer items-center justify-center rounded-full border font-medium whitespace-nowrap text-[var(--text-1)] transition-[background-color,transform,opacity] duration-150 select-none active:scale-[0.97] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[#007aff] disabled:cursor-not-allowed disabled:opacity-40 [&_svg]:shrink-0 ${tone} ${GLASS_CSS_SIZES[size]} ${block ? 'w-full' : ''} ${className}`}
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
          ? 'bg-[var(--control-bg)] text-[var(--critical)] border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] hover:bg-[var(--critical-bg)] active:opacity-80'
          : variant === 'subtle'
            ? 'bg-transparent border-transparent text-[var(--text-1)] hover:bg-[var(--hover)] active:bg-[var(--pressed)] active:text-[var(--text-2)]'
            : 'bg-[var(--control-bg)] text-[var(--text-1)] border-[var(--stroke-control-rest)] border-b-[var(--stroke-control-bottom-rest)] hover:bg-[var(--control-hover)] active:bg-[var(--control-pressed)] active:border-b-[var(--stroke-control-rest)] active:text-[var(--text-2)]'

  return (
    <button
      type={type}
      disabled={disabled || loading}
      className={`inline-flex shrink-0 cursor-pointer items-center justify-center rounded-[4px] border whitespace-nowrap transition-[background-color,border-color,color,opacity] duration-[83ms] ease-linear focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)] disabled:cursor-not-allowed disabled:opacity-45 ${WINUI_SIZES[size]} ${toneClass} ${block ? 'w-full' : ''} ${className}`}
      {...rest}
    >
      {icon && iconPosition === 'start' && icon}
      {children}
      {icon && iconPosition === 'end' && icon}
    </button>
  )
}
