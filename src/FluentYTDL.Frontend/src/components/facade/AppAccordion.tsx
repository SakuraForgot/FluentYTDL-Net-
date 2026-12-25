import type { ReactNode } from 'react'
import {
  Accordion,
  AccordionHeader,
  AccordionItem,
  AccordionPanel,
  AccordionTrigger,
} from '@ui-sdk/react/accordion'
import { ChevronDown } from 'lucide-react'
import {
  GlassAccordion,
  GlassAccordionContent,
  GlassAccordionItem,
  GlassAccordionTrigger,
} from '@/components/liquid-glass/glass-accordion'
import { useSkinStore } from '@/stores/useSkinStore'

export interface AccordionTileItem {
  value: string
  title: ReactNode
  content: ReactNode
}

export function AppAccordion({
  items,
  defaultValue = [],
  multiple = true,
  className = '',
}: {
  items: readonly AccordionTileItem[]
  defaultValue?: string[]
  multiple?: boolean
  className?: string
}) {
  const skinMaterial = useSkinStore((s) => s.material)
  const tempo = useSkinStore((s) => s.tempo)

  if (skinMaterial === 'liquid_glass') {
    return (
      <GlassAccordion
        variant="tiles"
        multiple={multiple}
        defaultValue={defaultValue}
        tempo={tempo}
        className={className}
      >
        {items.map((item) => (
          <GlassAccordionItem key={item.value} value={item.value}>
            <GlassAccordionTrigger>{item.title}</GlassAccordionTrigger>
            <GlassAccordionContent>{item.content}</GlassAccordionContent>
          </GlassAccordionItem>
        ))}
      </GlassAccordion>
    )
  }

  return (
    <Accordion multiple={multiple} defaultValue={defaultValue} className={`space-y-2 ${className}`}>
      {items.map((item) => (
        <AccordionItem
          key={item.value}
          value={item.value}
          className="overflow-hidden rounded-(--radius-card) border border-[var(--stroke)] bg-[var(--card-solid)] shadow-[var(--shadow-card)]"
        >
          <AccordionHeader className="m-0">
            <AccordionTrigger className="group flex w-full cursor-pointer items-center justify-between gap-3 px-4 py-3 text-left text-[14px] font-medium text-[var(--text-1)] transition-colors duration-[83ms] ease-linear hover:bg-[var(--hover)] active:bg-[var(--pressed)] focus-visible:outline-2 focus-visible:outline-offset-[-2px] focus-visible:outline-[var(--accent)]">
              <span className="min-w-0 flex-1">{item.title}</span>
              <ChevronDown
                aria-hidden="true"
                className="size-4 shrink-0 text-[var(--text-2)] transition-transform duration-150 ease-[cubic-bezier(0,0,0,1)] group-aria-expanded:rotate-180"
              />
            </AccordionTrigger>
          </AccordionHeader>
          <AccordionPanel className="border-t border-[var(--stroke)] bg-[var(--surface)]/55 px-4 py-3 text-[14px] text-[var(--text-2)]">
            {item.content}
          </AccordionPanel>
        </AccordionItem>
      ))}
    </Accordion>
  )
}
