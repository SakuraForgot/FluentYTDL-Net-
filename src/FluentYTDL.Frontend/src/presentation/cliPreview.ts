import type { YtDlpCliSpec } from '../contracts/generated'

/** Formats a resolved YtDlpCliSpec into a multi-line preview for Developer Mode (L3). */
export function formatCliSpecPreview(
  spec: YtDlpCliSpec | null | undefined,
  options?: { url?: string; outputDir?: string; filenameTemplate?: string; fragments?: number },
): string {
  if (!spec) return ''
  const parts: string[] = ['yt-dlp']
  if (spec.skipDownload) parts.push('--skip-download')
  if (spec.formatExpression) parts.push(`-f "${spec.formatExpression}"`)
  if (spec.formatSortArgs.length > 0) parts.push(`-S "${spec.formatSortArgs.join(',')}"`)
  if (spec.mergeOutputFormat) parts.push(`--merge-output-format ${spec.mergeOutputFormat}`)
  if (spec.audioMultistreams) parts.push('--audio-multistreams')
  if (spec.extractAudio) {
    parts.push('-x')
    if (spec.audioFormat) parts.push(`--audio-format ${spec.audioFormat}`)
    if (spec.audioQuality) parts.push(`--audio-quality ${spec.audioQuality}`)
  }
  if (spec.writeSub) parts.push('--write-subs')
  if (spec.writeAutoSub) parts.push('--write-auto-subs')
  if (spec.subLangs.length > 0) parts.push(`--sub-langs "${spec.subLangs.join(',')}"`)
  if (spec.embedSubs) parts.push('--embed-subs')
  if (spec.convertSubs) parts.push(`--convert-subs ${spec.convertSubs}`)
  if (spec.writeThumbnail) parts.push('--write-thumbnail')
  if (spec.convertThumbnails) parts.push(`--convert-thumbnails ${spec.convertThumbnails}`)
  if (spec.embedChapters) parts.push('--embed-chapters')
  if (!spec.noEmbedMetadata) parts.push('--embed-metadata')
  if (spec.downloadSections) parts.push(`--download-sections "${spec.downloadSections}"`)
  if (spec.forceKeyframesAtCuts) parts.push('--force-keyframes-at-cuts')
  if (spec.rateLimitArg) parts.push(`-r ${spec.rateLimitArg}`)
  if (options?.fragments && options.fragments > 1 && !spec.skipDownload) {
    parts.push(`-N ${options.fragments}`)
  }
  if (options?.outputDir && options?.filenameTemplate) {
    parts.push(`-o "${options.outputDir}\\${options.filenameTemplate}"`)
  }
  if (options?.url) parts.push(options.url)
  return parts.join(' \\\n  ')
}
