import { useSkinStore } from '@/stores/useSkinStore'

/**
 * DOM-paintable ambient canvas.
 * Note: bilalgursen/liquid-glass's `dom-snapshot.ts` reads real DOM element backgrounds
 * (solid colors, linear/radial gradients, images) and skips `::before`/`::after` & CSS filters.
 * Keeping soft multi-stop radial gradients directly on real `<div>` elements gives clear glass
 * controls and GlassLens rich light & chromatic edges to refract.
 */
export function StudioBackdrop() {
  const material = useSkinStore((s) => s.material)
  const ambientMode = useSkinStore((s) => s.ambientMode)
  const activeCoverUrl = useSkinStore((s) => s.activeCoverUrl)

  if (material !== 'liquid_glass') return null

  const minimalOpacity = ambientMode === 'minimal' ? 'opacity-35' : 'opacity-100'

  return (
    <div
      aria-hidden="true"
      className={`pointer-events-none fixed inset-0 z-0 overflow-hidden select-none transition-opacity duration-300 ${minimalOpacity}`}
    >
      {/* Light mode: one cool blue-to-periwinkle wash, enough edge for the floating glass to refract */}
      <div
        className="absolute inset-0 dark:hidden"
        style={{
          backgroundImage: [
            'radial-gradient(70% 62% at 8% 0%, rgba(150, 203, 255, 0.62), rgba(150, 203, 255, 0) 72%)',
            'radial-gradient(62% 64% at 96% 14%, rgba(176, 184, 255, 0.50), rgba(176, 184, 255, 0) 72%)',
            'radial-gradient(70% 58% at 62% 104%, rgba(140, 196, 246, 0.46), rgba(140, 196, 246, 0) 74%)',
            'linear-gradient(180deg, #edf3fb 0%, #e6edf8 100%)',
          ].join(','),
        }}
      />

      {/* Dark mode: the same two hues, dimmed */}
      <div
        className="absolute inset-0 hidden dark:block"
        style={{
          backgroundImage: [
            'radial-gradient(66% 60% at 8% 0%, rgba(38, 112, 226, 0.32), rgba(38, 112, 226, 0) 72%)',
            'radial-gradient(58% 60% at 96% 12%, rgba(88, 86, 214, 0.26), rgba(88, 86, 214, 0) 72%)',
            'radial-gradient(64% 54% at 62% 104%, rgba(24, 104, 190, 0.26), rgba(24, 104, 190, 0) 74%)',
          ].join(','),
        }}
      />

      {/* Cover-adaptive real <img> wash for clear glass refraction over media art */}
      {ambientMode === 'cover_adaptive' && activeCoverUrl && (
        <div
          className="absolute inset-0"
          style={{
            maskImage: 'linear-gradient(to bottom, transparent 0px, black 72px)',
            WebkitMaskImage: 'linear-gradient(to bottom, transparent 0px, black 72px)',
          }}
        >
          <img
            src={activeCoverUrl}
            alt=""
            className="h-full w-full scale-110 object-cover opacity-26 dark:opacity-20"
          />
          <div
            className="absolute inset-0"
            style={{
              background:
                'linear-gradient(180deg, rgba(238,242,248,0.60) 0%, rgba(238,242,248,0.78) 100%)',
            }}
          />
          <div
            className="absolute inset-0 hidden dark:block"
            style={{
              background:
                'linear-gradient(180deg, rgba(10,12,16,0.66) 0%, rgba(10,12,16,0.84) 100%)',
            }}
          />
        </div>
      )}
    </div>
  )
}
