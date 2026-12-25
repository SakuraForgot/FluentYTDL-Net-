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
      {/* Light mode: Rich multi-zone Apple studio washes reaching behind center cards, tables & docks */}
      <div
        className="absolute inset-0 dark:hidden"
        style={{
          backgroundImage: [
            'radial-gradient(64% 58% at 12% 10%, rgba(136, 214, 255, 0.56), rgba(136, 214, 255, 0) 74%)',
            'radial-gradient(58% 58% at 24% 56%, rgba(255, 192, 220, 0.44), rgba(255, 192, 220, 0) 74%)',
            'radial-gradient(60% 56% at 52% 46%, rgba(182, 216, 255, 0.34), rgba(182, 216, 255, 0) 72%)',
            'radial-gradient(62% 62% at 88% 20%, rgba(164, 190, 255, 0.46), rgba(164, 190, 255, 0) 72%)',
            'radial-gradient(56% 50% at 74% 84%, rgba(148, 232, 238, 0.40), rgba(148, 232, 238, 0) 74%)',
            'linear-gradient(135deg, rgba(226, 240, 255, 0.55) 0%, rgba(244, 238, 252, 0.42) 52%, rgba(228, 248, 250, 0.55) 100%)',
          ].join(','),
        }}
      />

      {/* Dark mode: Obsidian deep sapphire + violet-indigo + glacial cyan ribbons for dark glass bezel refraction */}
      <div
        className="absolute inset-0 hidden dark:block"
        style={{
          backgroundImage: [
            'radial-gradient(60% 54% at 14% 14%, rgba(36, 122, 255, 0.30), rgba(36, 122, 255, 0) 72%)',
            'radial-gradient(54% 52% at 28% 62%, rgba(124, 82, 242, 0.24), rgba(124, 82, 242, 0) 74%)',
            'radial-gradient(52% 48% at 56% 48%, rgba(28, 118, 212, 0.16), rgba(28, 118, 212, 0) 72%)',
            'radial-gradient(58% 56% at 88% 20%, rgba(28, 178, 218, 0.22), rgba(28, 178, 218, 0) 72%)',
            'radial-gradient(52% 48% at 76% 86%, rgba(56, 108, 218, 0.20), rgba(56, 108, 218, 0) 74%)',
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
