import type { IntentLayer } from '../contracts/generated'

export function createEmptyIntentLayer(): IntentLayer {
  return {
    deliveryMode: { state: 'inherit' },
    video: { state: 'inherit' },
    audio: { state: 'inherit' },
    subtitles: { state: 'inherit' },
    cover: { state: 'inherit' },
    clipSection: { state: 'inherit' },
    preferredContainer: { state: 'inherit' },
    audioExtract: { state: 'inherit' },
    outputDirectory: { state: 'inherit' },
    filenameTemplate: { state: 'inherit' },
    rateLimitKiBps: { state: 'inherit' },
    minAcceptableNominalTier: { state: 'inherit' },
    embedMetadata: { state: 'inherit' },
    embedChapters: { state: 'inherit' },
    loudnessNormalize: { state: 'inherit' },
  }
}

export function patchIntentLayer(base: IntentLayer, patch: Partial<IntentLayer>): IntentLayer {
  return {
    ...base,
    ...patch,
  }
}
