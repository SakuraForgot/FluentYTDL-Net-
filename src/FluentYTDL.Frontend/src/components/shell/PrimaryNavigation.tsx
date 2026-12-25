import { useMemo, useState } from 'react'
import { Download, FileSearch2, ListChecks, Menu, Settings } from 'lucide-react'
import { GlassTabBar } from '@/components/liquid-glass/glass-tab-bar'
import { AppProgressBar, AppSideNav, NavBadge, type NavItem } from '@/components/facade'
import { useI18n } from '@/i18n'
import { formatSpeed } from '@/presentation/format'
import { useAppStore, type NavTab } from '@/stores/useAppStore'
import { useSkinStore } from '@/stores/useSkinStore'
import { computeTaskCounts, isTaskActiveStatus, useTasksStore } from '@/stores/useTasksStore'
import { AccountStatusFlyout } from './AccountStatusFlyout'

const COMPACT_KEY = 'fytdl.sidebar.compact'

function readCompact(): boolean {
  try {
    return localStorage.getItem(COMPACT_KEY) === '1'
  } catch {
    return false
  }
}

export function PrimaryNavigation() {
  const { t } = useI18n()
  const activeTab = useAppStore((s) => s.activeTab)
  const navigateTo = useAppStore((s) => s.navigateTo)
  const navLayout = useSkinStore((s) => s.navLayout)
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')
  const tasks = useTasksStore((s) => s.tasks)
  const [compact, setCompact] = useState(readCompact)

  const counts = useMemo(() => computeTaskCounts(tasks), [tasks])
  const badge = counts.active > 0 ? counts.active : counts.attention > 0 ? counts.attention : null
  const badgeTone: 'accent' | 'critical' = counts.active > 0 ? 'accent' : 'critical'

  const navItems: readonly NavItem<NavTab>[] = useMemo(
    () => [
      { value: 'workbench', label: t('nav.download'), icon: <Download className="size-5" strokeWidth={1.6} /> },
      { value: 'tasks', label: t('nav.tasks'), icon: <ListChecks className="size-5" strokeWidth={1.6} />, badge, badgeTone },
      { value: 'inspector', label: t('nav.inspect'), icon: <FileSearch2 className="size-5" strokeWidth={1.6} /> },
      { value: 'settings', label: t('nav.settings'), icon: <Settings className="size-5" strokeWidth={1.6} /> },
    ],
    [t, badge, badgeTone],
  )

  if (isGlass && navLayout === 'bottom_dock') {
    return (
      <nav aria-label={t('nav.landmark')} className="pointer-events-none fixed inset-x-0 bottom-5 z-40 flex justify-center px-4">
        <GlassTabBar<NavTab>
          aria-label={t('nav.landmark')}
          items={navItems.map((item) => ({
            value: item.value,
            label: item.label,
            icon: (
              <span className="grid place-items-center">
                <span className="relative">
                  {item.icon}
                  <NavBadge item={item} corner />
                </span>
              </span>
            ),
          }))}
          value={activeTab}
          onValueChange={(next) => navigateTo(next)}
          className="app-tab-bar pointer-events-auto"
        />
      </nav>
    )
  }

  function toggleCompact() {
    const next = !compact
    setCompact(next)
    try {
      localStorage.setItem(COMPACT_KEY, next ? '1' : '0')
    } catch {
      // the choice then lasts for this session only
    }
  }

  return (
    <aside
      aria-label={t('nav.landmark')}
      className={`relative z-20 flex shrink-0 flex-col transition-[width] duration-200 ease-out ${
        isGlass
          ? `my-3 ml-3 rounded-[26px] border border-[var(--sheet-border)] bg-[var(--sheet-bg)] p-2.5 shadow-[var(--sheet-shadow)] ${compact ? 'w-[66px]' : 'w-[240px]'}`
          : `px-2 pb-3 ${compact ? 'w-[60px]' : 'w-[232px]'}`
      }`}
    >
      <button
        type="button"
        aria-label={t('nav.toggle')}
        aria-expanded={!compact}
        onClick={toggleCompact}
        className={`mb-2 grid h-10 w-11 cursor-pointer place-items-center text-[var(--text-1)] transition-colors hover:bg-[var(--hover-pill)] focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-[var(--accent)] ${
          isGlass ? 'rounded-[14px]' : 'rounded-(--radius-control)'
        }`}
      >
        <Menu className="size-5" strokeWidth={1.6} />
      </button>

      <AppSideNav
        items={navItems.slice(0, 3)}
        value={activeTab}
        onValueChange={(next) => navigateTo(next)}
        compact={compact}
        aria-label={t('nav.landmark')}
      />

      <div className="min-h-4 flex-1" />

      {!compact && <DownloadActivity onOpen={() => navigateTo('tasks')} />}

      <div className="mb-2 border-b border-[var(--divider)] pb-2">
        <AccountStatusFlyout place="sidebar" compact={compact} />
      </div>
      <AppSideNav
        items={navItems.slice(3)}
        value={activeTab}
        onValueChange={(next) => navigateTo(next)}
        compact={compact}
        aria-label={t('nav.settings')}
      />
    </aside>
  )
}

/** Running downloads at a glance: how many, how fast, how far. Gone when nothing runs. */
function DownloadActivity({ onOpen }: { onOpen: () => void }) {
  const { t } = useI18n()
  const isGlass = useSkinStore((s) => s.material === 'liquid_glass')
  const tasks = useTasksStore((s) => s.tasks)
  const running = tasks.filter(isTaskActiveStatus)
  if (running.length === 0) return null

  const speed = running.reduce((sum, x) => sum + (x.speedBytesPerSec ?? 0), 0)
  const progress = (running.reduce((sum, x) => sum + Math.max(0, Math.min(1, x.progressRatio)), 0) / running.length) * 100

  return (
    <button
      type="button"
      onClick={onOpen}
      className={`mb-2 flex w-full cursor-pointer flex-col gap-2 p-3 text-left transition-colors focus-visible:outline-2 focus-visible:outline-[var(--accent)] ${
        isGlass
          ? 'rounded-[16px] bg-[var(--muted)] hover:bg-[var(--pill-hover)]'
          : 'rounded-(--radius-card) border border-[var(--stroke)] bg-[var(--card)] hover:bg-[var(--card-hover)]'
      }`}
    >
      <span className="flex w-full items-baseline justify-between gap-2">
        <span className="truncate text-[14px] text-[var(--text-1)]">{t('nav.activity', { count: running.length })}</span>
        {speed > 0 && <span className="shrink-0 text-[12px] text-[var(--text-2)] tabular-nums">{formatSpeed(speed)}</span>}
      </span>
      <AppProgressBar value={progress} tone="active" className="w-full" />
    </button>
  )
}
