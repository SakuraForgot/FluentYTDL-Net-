import { useMemo } from 'react'
import { isTaskFileMissing, taskThumbnailUrl } from '@/presentation/tasks'
import { useSkinStore } from '@/stores/useSkinStore'
import { useTasksStore } from '@/stores/useTasksStore'

/**
 * What the Liquid Glass skin stands on: a plain system grey, so that content carries the colour and
 * glass is kept for what floats over it. "Follow cover" adds one still, blurred cover, as a music player does.
 */
// The host repeats these colours beside the page: see RenderLiquidBackdropBitmap in Win32WindowChrome.cs.
export function StudioBackdrop() {
  const material = useSkinStore((s) => s.material)
  const ambientMode = useSkinStore((s) => s.ambientMode)

  if (material !== 'liquid_glass') return null

  return (
    <div aria-hidden="true" className="pointer-events-none fixed inset-0 z-0 overflow-hidden select-none">
      {ambientMode === 'aurora' && (
        <>
          <div className="absolute inset-0 bg-[linear-gradient(180deg,#fbfbfd_0%,#f2f2f7_46%,#ececf1_100%)] dark:hidden" />
          <div className="absolute inset-0 hidden bg-[linear-gradient(180deg,#19191c_0%,#0f0f11_46%,#0a0a0b_100%)] dark:block" />
        </>
      )}
      {ambientMode === 'cover_adaptive' && <CoverWash />}
    </div>
  )
}

function CoverWash() {
  const activeCoverUrl = useSkinStore((s) => s.activeCoverUrl)
  const tasks = useTasksStore((s) => s.tasks)
  const latest = useMemo(() => {
    const task = tasks.find((x) => x.status === 'completed' && !isTaskFileMissing(x) && taskThumbnailUrl(x))
    return task ? taskThumbnailUrl(task) : null
  }, [tasks])
  const cover = activeCoverUrl ?? latest
  if (!cover) return null
  return (
    <>
      <img
        key={cover}
        src={cover}
        alt=""
        data-glass-skip=""
        className="absolute -inset-[12%] h-[124%] w-[124%] max-w-none object-cover opacity-55 blur-[72px] saturate-[1.7] dark:opacity-50"
      />
      <div className="absolute inset-0 bg-[rgba(246,246,250,0.7)] dark:bg-[rgba(12,12,14,0.5)]" />
      {/* Plain behind the title bar: the host paints the caption buttons there and cannot see the cover. */}
      <div className="absolute inset-x-0 top-0 h-52 bg-[linear-gradient(180deg,var(--stage)_52px,transparent)]" />
    </>
  )
}
