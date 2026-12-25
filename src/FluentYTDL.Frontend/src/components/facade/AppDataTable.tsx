import type { ReactNode } from 'react'
import { useSkinStore } from '@/stores/useSkinStore'
import { AppCard } from './AppCard'

export interface TableColumn<Row> {
  key: string
  header: string
  align?: 'left' | 'right'
  mono?: boolean
  render: (row: Row) => ReactNode
}

export function AppDataTable<Row extends { key: string }>({
  columns,
  rows,
  selectedKey,
  onRowClick,
  emptyText,
  className = '',
}: {
  columns: readonly TableColumn<Row>[]
  rows: readonly Row[]
  selectedKey?: string | null
  onRowClick?: (row: Row) => void
  emptyText?: string
  className?: string
}) {
  const skinMaterial = useSkinStore((s) => s.material)
  const isGlass = skinMaterial === 'liquid_glass'

  if (rows.length === 0 && emptyText) {
    if (isGlass) {
      return (
        <AppCard variant="panel" className={`p-6 text-center text-[14px] text-[var(--text-2)] ${className}`}>
          {emptyText}
        </AppCard>
      )
    }
    return (
      <div className={`rounded-(--radius-card) border border-[var(--border)] bg-[var(--card)] p-6 text-center text-[14px] text-[var(--text-2)] ${className}`}>
        {emptyText}
      </div>
    )
  }

  const tableNode = (
    <table className="w-full border-separate border-spacing-0 text-left text-[14px]">
      <thead>
        <tr
          className={`text-[12px] font-semibold text-[var(--text-2)] ${
            isGlass ? 'bg-black/[0.035] dark:bg-white/[0.05]' : 'border-b border-[var(--divider)] bg-[var(--card-alt)]'
          }`}
        >
          {columns.map((c, idx) => (
            <th
              key={c.key}
              className={`border-b border-[var(--divider)] px-3.5 py-2.5 whitespace-nowrap ${
                c.align === 'right' ? 'text-right' : 'text-left'
              } ${isGlass && idx === 0 ? 'rounded-tl-xl' : ''} ${
                isGlass && idx === columns.length - 1 ? 'rounded-tr-xl' : ''
              }`}
            >
              {c.header}
            </th>
          ))}
        </tr>
      </thead>
      <tbody>
        {rows.map((r, rIdx) => {
          const active = selectedKey !== undefined && selectedKey === r.key
          const isLast = rIdx === rows.length - 1
          return (
            <tr
              key={r.key}
              onClick={onRowClick ? () => onRowClick(r) : undefined}
              className={`transition-colors ${onRowClick ? 'cursor-pointer' : ''} ${
                active
                  ? isGlass
                    ? 'bg-[#007aff]/12 dark:bg-[#0a84ff]/20'
                    : 'bg-[var(--accent-soft)]'
                  : 'hover:bg-[var(--overlay-hover)]'
              }`}
            >
              {columns.map((c) => (
                <td
                  key={c.key}
                  className={`px-3.5 py-2.5 whitespace-nowrap ${!isLast ? 'border-b border-[var(--divider)]' : ''} ${
                    c.align === 'right' ? 'text-right tabular-nums' : ''
                  } ${c.mono ? 'font-mono text-[12px]' : ''}`}
                >
                  {c.render(r)}
                </td>
              ))}
            </tr>
          )
        })}
      </tbody>
    </table>
  )

  if (isGlass) {
    return (
      <AppCard variant="panel" className={`p-1.5 ${className}`}>
        <div className="overflow-x-auto rounded-xl">{tableNode}</div>
      </AppCard>
    )
  }

  return (
    <div className={`overflow-x-auto rounded-(--radius-card) border border-[var(--border)] bg-[var(--card)] shadow-[var(--shadow-panel)] ${className}`}>
      {tableNode}
    </div>
  )
}
