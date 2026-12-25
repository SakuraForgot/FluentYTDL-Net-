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
  const radius = isGlass ? (width >= 180 ? 'rounded-[16px]' : 'rounded-[10px]') : 'rounded-(--radius-control)'

  return (
    <div
      className={`relative shrink-0 overflow-hidden bg-[var(--muted)] ${radius} ${className}`}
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
        >
          <Film className="size-5 opacity-75" />
        </div>
      )}
      {duration && (
        <span
          className={`absolute right-1 bottom-1 rounded-[5px] bg-black/75 px-1 text-[12px] leading-[17px] text-white tabular-nums`}
        >
          {duration}
        </span>
      )}
    </div>
  )
}
