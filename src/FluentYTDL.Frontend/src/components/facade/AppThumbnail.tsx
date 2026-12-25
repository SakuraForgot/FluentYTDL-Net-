import { useState } from 'react'
import { Film } from 'lucide-react'
import { useSkinStore } from '@/stores/useSkinStore'

export function AppThumbnail({
  src,
  alt = '',
  width = 160,
  duration,
  className = '',
}: {
  src: string | null | undefined
  alt?: string
  width?: number
  duration?: string | null
  className?: string
}) {
  const skinMaterial = useSkinStore((s) => s.material)
  const isGlass = skinMaterial === 'liquid_glass'
  const [failed, setFailed] = useState(false)
  const radius = isGlass ? (width >= 180 ? 'rounded-2xl' : width >= 160 ? 'rounded-xl' : 'rounded-lg') : 'rounded-[4px]'

  return (
    <div
      className={`relative shrink-0 overflow-hidden border border-[var(--border)] bg-[var(--muted)] ${
        isGlass ? 'shadow-sm' : ''
      } ${radius} ${className}`}
      style={{ width, aspectRatio: '16 / 9' }}
    >
      {src && !failed ? (
        <img
          src={src}
          alt={alt}
          loading="lazy"
          onError={() => setFailed(true)}
          className="h-full w-full object-cover"
        />
      ) : (
        <div
          className="grid h-full w-full place-items-center text-[var(--text-3)]"
          style={{
            background:
              'linear-gradient(135deg, rgba(0, 122, 255, 0.14) 0%, rgba(99, 102, 241, 0.14) 55%, rgba(14, 165, 233, 0.12) 100%)',
          }}
        >
          <Film className="size-5 opacity-75" />
        </div>
      )}
      {isGlass && (
        <span
          aria-hidden="true"
          className="pointer-events-none absolute inset-0 rounded-[inherit] ring-1 ring-inset ring-white/45 dark:ring-white/15"
        />
      )}
      {duration && (
        <span
          className={`absolute right-1.5 bottom-1.5 px-1.5 py-px font-mono text-[11px] leading-4 font-semibold text-white ${
            isGlass ? 'rounded-full bg-black/60 backdrop-blur-sm' : 'rounded-[3px] bg-black/75'
          }`}
        >
          {duration}
        </span>
      )}
    </div>
  )
}
