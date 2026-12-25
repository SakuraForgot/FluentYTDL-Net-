import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { useVirtualizer } from '@tanstack/react-virtual'
import { useSkinStore } from '@/stores/useSkinStore'

/**
 * Virtualised rows that scroll with the page (`main`), so long lists have no scrollbar of their own.
 * Row heights are measured, so a row may expand. Rows carry `.app-list-row`: spaced cards in Fluent, hairlines in Liquid Glass.
 */
export function VirtualRows<T>({
  items,
  getKey,
  estimateSize,
  renderRow,
  onRangeChange,
  className = '',
}: {
  items: readonly T[]
  getKey: (item: T) => string
  estimateSize: number
  renderRow: (item: T, index: number) => ReactNode
  onRangeChange?: (start: number, end: number) => void
  className?: string
}) {
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')
  const listRef = useRef<HTMLDivElement>(null)
  const [scroller, setScroller] = useState<HTMLElement | null>(null)
  const [scrollMargin, setScrollMargin] = useState(0)

  useLayoutEffect(() => {
    const list = listRef.current
    const main = list?.closest('main') ?? null
    setScroller(main)
    if (!list || !main) return

    // offsetTop ignores the page-enter transform, so a list mounted mid-animation still measures right.
    const measure = () => {
      let top = 0
      let el: HTMLElement | null = list
      while (el && el !== main) {
        top += el.offsetTop
        el = el.offsetParent as HTMLElement | null
      }
      if (el === null) top -= main.offsetTop
      setScrollMargin(top)
    }
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(main)
    if (main.firstElementChild) observer.observe(main.firstElementChild)
    return () => observer.disconnect()
  }, [])

  const virtualizer = useVirtualizer({
    count: items.length,
    getScrollElement: () => scroller,
    estimateSize: () => estimateSize,
    getItemKey: (index) => getKey(items[index]),
    overscan: 6,
    gap: isGlass ? 0 : 8,
    scrollMargin,
  })

  const range = virtualizer.range
  const start = range?.startIndex ?? -1
  const end = range?.endIndex ?? -1
  useEffect(() => {
    if (start >= 0) onRangeChange?.(start, end)
  }, [start, end, onRangeChange])

  return (
    <div ref={listRef} role="list" className={`relative ${className}`} style={{ height: virtualizer.getTotalSize() }}>
      {virtualizer.getVirtualItems().map((row) => (
        <div
          key={row.key}
          role="listitem"
          aria-setsize={items.length}
          aria-posinset={row.index + 1}
          data-index={row.index}
          ref={virtualizer.measureElement}
          className={`absolute inset-x-0 top-0 ${isGlass && row.index > 0 ? 'border-t border-[var(--divider)]' : ''}`}
          style={{ transform: `translateY(${row.start - scrollMargin}px)` }}
        >
          {renderRow(items[row.index], row.index)}
        </div>
      ))}
    </div>
  )
}
