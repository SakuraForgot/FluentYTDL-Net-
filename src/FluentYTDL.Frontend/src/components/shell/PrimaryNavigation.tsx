import { useMemo, useState } from 'react'
import { Download, FileSearch2, ListChecks, PanelLeftClose, PanelLeftOpen, Settings } from 'lucide-react'
import { useAppStore, type NavTab } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { computeTaskCounts, useTasksStore } from '@/stores/useTasksStore'
import { useI18n } from '@/i18n'
import { AppButton, AppNavLensBar, type NavLensItem } from '@/components/facade'

export function PrimaryNavigation() {
  const { t } = useI18n()
  const activeTab = useAppStore((s) => s.activeTab)
  const navigateTo = useAppStore((s) => s.navigateTo)
  const navLayout = useSkinStore((s) => s.navLayout)
  const material = useSkinStore((s) => s.material)
  const tasks = useTasksStore((s) => s.tasks)
  const [compact, setCompact] = useState(false)

  const counts = useMemo(() => computeTaskCounts(tasks), [tasks])
  const badge = counts.active > 0 ? counts.active : counts.attention > 0 ? counts.attention : null
  const badgeTone: 'accent' | 'critical' = counts.active > 0 ? 'accent' : 'critical'

  const navItems: readonly NavLensItem<NavTab>[] = useMemo(
    () => [
      { value: 'workbench', label: t('nav.download'), icon: <Download className="size-[18px]" /> },
      { value: 'tasks', label: t('nav.tasks'), icon: <ListChecks className="size-[18px]" />, badge, badgeTone },
      { value: 'inspector', label: t('nav.inspect'), icon: <FileSearch2 className="size-[18px]" /> },
      { value: 'settings', label: t('nav.settings'), icon: <Settings className="size-[18px]" /> },
    ],
    [t, badge, badgeTone],
  )

  const useBottomDock = material === 'liquid_glass' && navLayout === 'bottom_dock'

  if (useBottomDock) {
    return (
      <div className="pointer-events-none fixed inset-x-0 bottom-4 z-40 flex justify-center px-4">
        <nav className="pointer-events-auto" aria-label={t('nav.landmark')}>
          <AppNavLensBar
            items={navItems}
            value={activeTab}
            onValueChange={(next) => navigateTo(next)}
            orientation="horizontal"
            aria-label={t('nav.landmark')}
          />
        </nav>
      </div>
    )
  }

  return (
    <aside
      aria-label={t('nav.landmark')}
      className={`relative z-20 flex shrink-0 flex-col gap-2 px-3 pb-3 transition-[width] duration-200 ${
        compact ? 'w-[74px]' : 'w-[214px]'
      }`}
    >
      <div className="flex-1">
        <AppNavLensBar
          items={navItems.slice(0, 3)}
          value={activeTab}
          onValueChange={(next) => navigateTo(next)}
          orientation="vertical"
          compact={compact}
          aria-label={t('nav.landmark')}
        />
      </div>

      <div className={`flex items-center gap-1.5 ${compact ? 'flex-col' : ''}`}>
        <div className="min-w-0 flex-1">
          <AppNavLensBar
            items={[navItems[3]]}
            value={activeTab}
            onValueChange={(next) => navigateTo(next)}
            orientation="vertical"
            compact={compact}
            aria-label={t('nav.settings')}
          />
        </div>
        <AppButton
          size="sm"
          variant="clear"
          pull={false}
          aria-label={t('nav.toggle')}
          aria-expanded={!compact}
          onClick={() => setCompact((c) => !c)}
          className="size-10! rounded-xl! px-0!"
        >
          {compact ? <PanelLeftOpen className="size-4" /> : <PanelLeftClose className="size-4" />}
        </AppButton>
      </div>
    </aside>
  )
}
