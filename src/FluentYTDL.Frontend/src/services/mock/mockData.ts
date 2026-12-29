import type {
  AccountAuthStatus,
  AccountPlatformKind,
  AccountProfileRecord,
  AppSettings,
  AudioStreamFact,
  CanonicalMedia,
  MediaSummary,
  NotificationRecord,
  PotDiagnosticStatus,
  SubtitleTrackFact,
  TaskRecord,
  TaskStreamProgress,
  ToolStatusRecord,
  TraceLogEntry,
  VideoStreamFact,
} from '../../contracts/generated'

/* Sample facts for the browser mock host (VITE_MOCK_HOST=1). Mirrors the interactive prototype. */

export const MOCK_DOWNLOAD_DIR = 'C:\\Users\\Me\\Downloads'

export const SAMPLE_URLS = {
  single: 'https://www.youtube.com/watch?v=Qx7pLm2Lf0A',
  compound: 'https://www.youtube.com/watch?v=Qx7pLm2Lf0A&list=PLw8Lofoten24',
  playlist: 'https://www.youtube.com/playlist?list=PLw8Lofoten24',
  channel: 'https://www.youtube.com/@arcticframes',
  bad: 'https://www.youtube.com/@arcticframes/community',
}

function thumb(seed: string): string {
  return `https://picsum.photos/seed/${encodeURIComponent(seed)}/320/180`
}

function v(formatId: string, w: number, h: number, tier: number, fps: number, codec: VideoStreamFact['codecFamily'], hdr: boolean, kbps: number, size: number): VideoStreamFact {
  return {
    formatId, ext: codec === 'avc1' ? 'mp4' : 'webm', width: w, height: h, shortEdge: Math.min(w, h), effectiveShortEdge: tier, nominalTier: tier,
    fps, dynamicRange: hdr ? 'hdr10' : 'sdr', rawDynamicRange: hdr ? 'HDR10' : 'SDR', codecFamily: codec,
    rawVideoCodec: codec === 'avc1' ? 'avc1.640028' : codec === 'av1' ? 'av01.0.12M.10' : 'vp09.00.51.08', videoBitrateKbps: kbps, totalBitrateKbps: kbps,
    hasBundledAudio: false, sizeBytes: size, sizeKind: 'estimated', protocol: 'https', formatNote: null,
    isMissingPot: false, isDamagedOrBroken: false, hasMaybeDrm: false,
  }
}

function a(formatId: string, lang: string, role: AudioStreamFact['role'], codec: AudioStreamFact['codecFamily'], kbps: number, size: number): AudioStreamFact {
  return {
    formatId, ext: codec === 'aac' ? 'm4a' : 'webm', codecFamily: codec, rawAudioCodec: codec === 'aac' ? 'mp4a.40.2' : 'opus', languageCode: lang,
    displayLanguage: null, role, languagePreference: null, audioBitrateKbps: kbps, sampleRateHz: 48000, channels: 2,
    sizeBytes: size, sizeKind: 'estimated', formatNote: null,
    isMissingPot: false, isDamagedOrBroken: false, hasMaybeDrm: false,
  }
}

function sub(trackId: string, lang: string, kind: SubtitleTrackFact['sourceKind'], name: string): SubtitleTrackFact {
  return { trackId, extractorLangKey: lang, targetLanguage: lang, sourceLanguage: kind === 'auto_translated' ? 'en' : null, displayName: name, sourceKind: kind, qualityRank: kind === 'manual' ? 0 : 1, representations: [{ ext: 'vtt', name }] }
}

export function summary(id: string, title: string, duration: number, idx: number | null, channel = 'Arctic Frames'): MediaSummary {
  return {
    mediaId: id, platform: 'youtube', canonicalUrl: `https://www.youtube.com/watch?v=${id}`, title, channelName: channel, channelId: 'UCarcticframes',
    durationSeconds: duration, liveState: 'not_live', previewThumbnailUrl: thumb(id), playlistIndex: idx, availabilityCode: null,
  }
}

export const AURORA: CanonicalMedia = {
  summary: summary('Qx7pLm2Lf0A', 'Aurora over Lofoten — 4K HDR Timelapse', 768, null),
  originalLanguage: 'en',
  videoStreams: [
    v('701', 3840, 2160, 2160, 60, 'vp9', true, 17800, 1.71e9),
    v('401', 3840, 2160, 2160, 60, 'av1', true, 14100, 1.35e9),
    v('700', 2560, 1440, 1440, 60, 'vp9', true, 9600, 9.21e8),
    v('303', 1920, 1080, 1080, 60, 'vp9', false, 4300, 4.12e8),
    v('299', 1920, 1080, 1080, 60, 'avc1', false, 5200, 4.99e8),
    v('302', 1280, 720, 720, 60, 'vp9', false, 2100, 2.01e8),
    v('136', 1280, 720, 720, 30, 'avc1', false, 1600, 1.54e8),
    { ...v('22', 1280, 720, 720, 30, 'avc1', false, 1500, 1.44e8), hasBundledAudio: true },
    v('135', 854, 480, 480, 30, 'avc1', false, 900, 8.6e7),
    { ...v('18', 640, 360, 360, 30, 'avc1', false, 650, 6.2e7), hasBundledAudio: true },
  ],
  audioStreams: [
    a('251', 'en', 'original', 'opus', 160, 1.54e7),
    a('140', 'en', 'original', 'aac', 128, 1.23e7),
    a('250', 'en', 'original', 'opus', 70, 6.7e6),
    a('251-zh', 'zh-Hans', 'dub', 'opus', 128, 1.21e7),
    a('251-ja', 'ja', 'dub', 'opus', 128, 1.2e7),
  ],
  subtitleTracks: [
    sub('zh-Hans', 'zh-Hans', 'manual', '中文（简体）'),
    sub('en', 'en', 'manual', 'English'),
    sub('ja', 'ja', 'manual', '日本語'),
    sub('en-orig', 'en', 'asr', 'English (auto-generated)'),
    sub('fr-en', 'fr', 'auto_translated', 'Français'),
    sub('de-en', 'de', 'auto_translated', 'Deutsch'),
  ],
  thumbnails: [
    { candidateId: 'maxresdefault', url: `https://picsum.photos/seed/${encodeURIComponent('Qx7pLm2Lf0A')}/1280/720`, ext: 'jpg', width: 1280, height: 720, preference: 0, probeState: 'available', contentLengthBytes: 248320 },
    { candidateId: 'sddefault', url: `https://picsum.photos/seed/${encodeURIComponent('Qx7pLm2Lf0A')}/640/480`, ext: 'jpg', width: 640, height: 480, preference: -1, probeState: 'unprobed', contentLengthBytes: null },
    { candidateId: 'hqdefault', url: `https://picsum.photos/seed/${encodeURIComponent('Qx7pLm2Lf0A')}/480/360`, ext: 'webp', width: 480, height: 360, preference: -2, probeState: 'unprobed', contentLengthBytes: null },
    { candidateId: '0', url: `https://picsum.photos/seed/${encodeURIComponent('Qx7pLm2Lf0A_0')}/120/90`, ext: 'jpg', width: 120, height: 90, preference: -37, probeState: 'placeholder_too_small', contentLengthBytes: 2410 },
  ],
  chaptersCount: 6,
  sabrRestrictedSuspected: false,
  maxNominalVideoTier: 2160,
  fetchedAtUtc: new Date().toISOString(),
  accountScopeKey: 'main',
  resolvedAsGuest: false,
  hasMissingPotStreams: false,
  missingPotVideoTier: null,
  tags: null,
  ytDlpCore: 'stable',
}

export const EP_TITLES = ['Arrival in Svolvær', 'Reine at Blue Hour', 'Chasing the Corona', 'Storm over Hamnøy', 'Fishing Village Nights', 'Kvalvika Beach Hike', 'Midwinter Sun Returns', 'Northern Lights Field Guide', 'Henningsvær by Drone', 'Ice on Selfjord', 'Camping at −18 °C', 'Timelapse Gear Breakdown', 'The Green Ribbon', 'Cod Season', 'Polar Night Colours', 'Moon over Flakstad', 'Aurora Forecast Explained', 'Ferry to Bodø', 'Snowstorm Edit', 'Last Light at Uttakleiv', 'Editing HDR Footage', 'Q&A from the Cabin', 'Behind the Lens', 'Season Finale']

/** Builds per-item media for a playlist entry with a deterministic max tier. */
export function mediaForSummary(s: MediaSummary): CanonicalMedia {
  const n = s.playlistIndex ?? (s.mediaId.length % 4)
  const max = [2160, 1080, 720, 1440][n % 4]
  const dur = s.durationSeconds ?? 300
  const k = dur / 768
  const streams = AURORA.videoStreams.filter((x) => x.nominalTier <= max).map((x) => ({ ...x, sizeBytes: Math.round((x.sizeBytes ?? 0) * k) }))
  return {
    ...AURORA,
    summary: s,
    videoStreams: streams,
    audioStreams: AURORA.audioStreams.slice(0, 3).map((x) => ({ ...x, sizeBytes: Math.round((x.sizeBytes ?? 0) * k) })),
    subtitleTracks: AURORA.subtitleTracks.slice(0, 2),
    maxNominalVideoTier: max,
    chaptersCount: 0,
  }
}

export function defaultSettings(): AppSettings {
  return {
    schemaVersion: 1,
    language: 'auto',
    theme: 'system',
    backdrop: 'solid',
    closeBehavior: 'minimize_to_tray',
    taskDeletionPolicy: 'always_ask',
    failedTaskRetentionDays: 30,
    clipboardMonitorEnabled: true,
    clipboardActionMode: 'prompt',
    welcomeGuideShownForVersion: '4.0.0',
    desktopShortcutEnabled: true,
    startMenuShortcutEnabled: true,
    addToolsToUserPath: false,
    proxyMode: 'system',
    proxyAddress: '',
    maxConcurrentExtractions: 2,
    maxConcurrentDownloads: 2,
    concurrentFragments: 4,
    retryBudget: 10,
    perTaskRateLimitKiBps: null,
    guestCore: null,
    accountCore: null,
    firstRoute: 'guest',
    restrictedQuality: 'shelve',
    skipKnownVideos: true,
    numberListItems: false,
    omittedMetadata: null,
    presets: null,
    activePresetId: null,
    switchRouteOnFailure: true,
    appUpdateChannel: 'stable',
    skippedAppVersion: null,
    potEnabled: true,
    temporaryAnonymousMode: false,
    autoRenewAccounts: true,
    autoDownloadOnPaste: false,
    customDiscoveryArgs: '',
    customDownloadArgs: '',
    allowUnsafeCustomArgs: false,
    developerMode: false,
    uiMaterial: 'fluent',
    navLayout: 'bottom_dock',
    glassTempo: 'default',
    ambientMode: 'aurora',
    defaultPreset: {
      deliveryMode: 'video_with_audio',
      video: { state: 'auto', maxNominalTier: null, preferredCodec: null, preferHdr: false },
      audio: { state: 'auto', strategy: 'original_first', preferredLangs: ['zh-Hans', 'en'], allowDescriptive: false, enableMultistreams: false, quality: 'best' },
      subtitles: { state: 'disabled' },
      subtitleDefaults: { preferredLangs: ['zh-Hans', 'en'], sourcePolicy: 'manual_and_asr', maxLanguages: null, outputFormat: 'srt', embed: true, keepExternal: false },
      cover: { state: 'auto', outputFormat: 'jpg', embed: true, saveExternal: false },
      preferredContainer: 'auto',
      audioExtractPreset: 'best_original',
      outputDirectory: MOCK_DOWNLOAD_DIR,
      filenameTemplate: '%(title)s [%(id)s].%(ext)s',
      rateLimitKiBps: null,
      minAcceptableNominalTier: null,
      embedMetadata: true,
      embedChapters: true,
      loudnessNormalize: false,
      blindPlaylistExpand: { policy: 'auto_within_threshold', autoThreshold: 50, hardMaxItems: 500 },
    },
  }
}

const MOCK_AVATAR =
  "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 40 40'%3E%3Crect width='40' height='40' fill='%23f4a261'/%3E%3Ccircle cx='20' cy='16' r='7' fill='%23fff'/%3E%3Cellipse cx='20' cy='36' rx='13' ry='11' fill='%23fff'/%3E%3C/svg%3E"

export function mockAccount(over: Partial<AccountProfileRecord> & Pick<AccountProfileRecord, 'profileId' | 'platform' | 'label'>): AccountProfileRecord {
  return {
    dpapiFileName: `${over.profileId}.dpapi`,
    sabrOnly: false,
    isActive: false,
    createdAtUtc: '2026-10-01T08:00:00Z',
    updatedAtUtc: '2026-11-16T08:00:00Z',
    displayName: null,
    handle: null,
    avatarDataUri: null,
    externalIdHash: null,
    source: 'browser',
    browserProfileName: null,
    loginGeneration: 1,
    sessionState: 'ready',
    lastRenewedAtUtc: null,
    ...over,
  }
}

export function authStatus(platform: 'youtube' | 'x'): AccountAuthStatus {
  const yt = platform === 'youtube'
  return {
    activeProfileId: yt ? 'main' : null,
    platform,
    hasSavedCookie: yt,
    cookieCount: yt ? 34 : 0,
    hasValidAuthMarker: yt,
    sabrOnly: false,
    temporaryAnonymousActive: false,
    updatedAtText: yt ? new Date(Date.now() - 3 * 86400000).toISOString() : null,
    errorMessage: null,
    profiles: yt
      ? [
          mockAccount({ profileId: 'main', platform, label: 'Alice Chen', displayName: 'Alice Chen', handle: '@alicechen', avatarDataUri: MOCK_AVATAR, isActive: true, lastRenewedAtUtc: new Date(Date.now() - 3 * 3600000).toISOString() }),
          mockAccount({ profileId: 'alt', platform, label: '工作号', displayName: 'Studio Backup', sessionState: 'sign_in_required' }),
          mockAccount({ profileId: 'old', platform, label: 'cookies.txt', source: 'imported', sessionState: 'imported' }),
        ]
      : [],
  }
}

export const TOOLS: ToolStatusRecord[] = [
  { kind: 'yt_dlp', executablePath: 'C:\\FluentYTDL\\tools\\yt-dlp\\stable\\yt-dlp.exe', exists: true, version: '2026.10.24', compatible: true, note: null, statusCode: null, pendingVersion: null, channel: 'stable', ytDlpCore: 'stable', releaseTag: null },
  { kind: 'yt_dlp', executablePath: 'C:\\FluentYTDL\\tools\\yt-dlp\\nightly\\yt-dlp.exe', exists: false, version: null, compatible: false, note: null, statusCode: null, pendingVersion: null, channel: null, ytDlpCore: 'nightly', releaseTag: null },
  { kind: 'yt_dlp', executablePath: 'C:\\FluentYTDL\\tools\\yt-dlp\\master\\yt-dlp.exe', exists: false, version: null, compatible: false, note: null, statusCode: null, pendingVersion: null, channel: null, ytDlpCore: 'master', releaseTag: null },
  { kind: 'yt_dlp', executablePath: 'C:\\FluentYTDL\\tools\\yt-dlp\\sabr\\yt-dlp.exe', exists: true, version: '2026.10.24', compatible: true, note: null, statusCode: null, pendingVersion: null, channel: 'sabr', ytDlpCore: 'sabr', releaseTag: null },
  { kind: 'ffmpeg', executablePath: 'C:\\FluentYTDL\\tools\\ffmpeg.exe', exists: true, version: 'N-127276-g8e9db1f152-20261010', compatible: true, note: null, statusCode: null, pendingVersion: null, channel: null, ytDlpCore: null, releaseTag: null },
  { kind: 'ffprobe', executablePath: 'C:\\FluentYTDL\\tools\\ffprobe.exe', exists: true, version: 'N-127276-g8e9db1f152-20261010', compatible: true, note: null, statusCode: null, pendingVersion: null, channel: null, ytDlpCore: null, releaseTag: null },
  { kind: 'deno', executablePath: 'C:\\FluentYTDL\\tools\\deno.exe', exists: true, version: '2.9.7', compatible: true, note: null, statusCode: null, pendingVersion: null, channel: null, ytDlpCore: null, releaseTag: null },
  { kind: 'atomic_parsley', executablePath: 'C:\\FluentYTDL\\tools\\AtomicParsley.exe', exists: true, version: '20240608.083822.0 1ed9031', compatible: true, note: null, statusCode: null, pendingVersion: null, channel: null, ytDlpCore: null, releaseTag: null },
  { kind: 'pot_provider', executablePath: 'C:\\FluentYTDL\\tools\\pot-provider\\server\\src\\main.ts', exists: true, version: '2.0.2', compatible: true, note: null, statusCode: 'pot_healthy', pendingVersion: null, channel: null, ytDlpCore: null, releaseTag: null },
]

export const POT: PotDiagnosticStatus = {
  denoReady: true, serverRunning: true, port: 4416, version: '2.0.2', uptimeSeconds: 5400, statusCode: 'pot_healthy', pendingVersion: null,
  probeSteps: [
    { stepKey: 'deno_binary', passed: true, detail: 'C:\\FluentYTDL\\tools\\deno\\deno.exe (v2.9.7)' },
    { stepKey: 'pot_bundle', passed: true, detail: 'Bundle 2.0.2 verified' },
    { stepKey: 'http_ping', passed: true, detail: 'Ready v2.0.2 (5400s)' },
    { stepKey: 'minter_endpoint', passed: true, detail: 'HTTP /minter_cache reachable' },
    { stepKey: 'ytdlp_plugin', passed: true, detail: 'yt-dlp verified plugin' },
  ],
}

const SAMPLE_PLAN_JSON = JSON.stringify({
  deliveryMode: 'video_with_audio',
  video: { enabled: true, selectedNominalTier: 1080, selectedCodecLabel: 'VP9', dynamicRange: 'sdr' },
  postProcessSteps: [
    { stepKey: 'merge_mux', owner: 'yt_dlp_native', targetScope: 'mkv' },
    { stepKey: 'embed_cover_and_metadata', owner: 'app_ffmpeg_metadata', targetScope: 'mkv' },
  ],
})

/** Side-by-side video and audio, the audio running well ahead. */
export function mockStreams(totalBytes: number, ratio: number): TaskStreamProgress[] {
  const audioTotal = Math.round(totalBytes * 0.04)
  const videoTotal = totalBytes - audioTotal
  const done = totalBytes * ratio
  const audioDone = Math.min(audioTotal, Math.round(audioTotal * ratio * 1.8))
  const videoDone = Math.min(videoTotal, Math.max(0, Math.round(done - audioDone)))
  const part = (kind: 'video' | 'audio', downloadedBytes: number, total: number): TaskStreamProgress => ({
    kind, index: null, downloadedBytes, totalBytes: total, totalBytesIsEstimate: false,
    ratio: downloadedBytes / total, isStarted: true, isFinished: downloadedBytes >= total,
  })
  return [part('video', videoDone, videoTotal), part('audio', audioDone, audioTotal)]
}

function task(partial: Partial<TaskRecord> & Pick<TaskRecord, 'id' | 'title' | 'status'>): TaskRecord {
  const now = Date.now()
  return {
    url: SAMPLE_URLS.single, normalizedUrl: SAMPLE_URLS.single, platform: 'youtube', videoId: partial.id, channelName: 'Arctic Frames', durationSeconds: 600,
    statusDetailCode: null, progressRatio: 0, speedBytesPerSec: null, etaSeconds: null, downloadedBytes: null, totalBytes: null,
    effectiveIntentJson: JSON.stringify({ deliveryMode: 'video_with_audio', video: { state: 'auto', maxNominalTier: 1080, preferredCodec: null, preferHdr: false }, audio: { state: 'auto', strategy: 'original_first', preferredLangs: ['en'], allowDescriptive: false, enableMultistreams: false, quality: 'best' }, subtitles: { state: 'auto', preferredLangs: ['zh-Hans'], sourcePolicy: 'manual_only', maxLanguages: null, outputFormat: 'srt', embed: true, keepExternal: false }, cover: { state: 'auto', outputFormat: 'jpg', embed: true, saveExternal: false }, preferredContainer: 'auto', audioExtractPreset: 'mp3_320', outputDirectory: MOCK_DOWNLOAD_DIR, filenameTemplate: '%(title)s.%(ext)s', rateLimitKiBps: null, minAcceptableNominalTier: null, embedMetadata: true, embedChapters: true, loudnessNormalize: false }),
    executionPlanJson: null, diagnosisJson: null, failureLogPath: null,
    createdAtMs: now - 3600_000, updatedAtMs: now, completedAtMs: null, artifacts: [],
    thumbnailUrl: thumb(partial.id), activeStreamKind: null, activeStreamIndex: null, activeStreamTotal: null, activePostProcessKind: null, streams: null, totalBytesIsEstimate: false,
    ...partial,
  }
}

export function initialTasks(): TaskRecord[] {
  const now = Date.now()
  return [
    task({ id: 'nlfg01xxxxx', title: 'Northern Lights Field Guide', status: 'downloading', activeStreamKind: 'video', executionPlanJson: SAMPLE_PLAN_JSON, streams: mockStreams(4.12e8, 0.46), progressRatio: 0.46, speedBytesPerSec: 3.4e6, etaSeconds: 66, downloadedBytes: 1.9e8, totalBytes: 4.12e8, updatedAtMs: now }),
    task({ id: 'storm02xxxx', title: 'Storm over Hamnøy', status: 'queued', updatedAtMs: now - 1000 }),
    task({
      id: 'mbrqa03xxxx', title: 'Members-only Q&A from the Cabin', status: 'attention_needed', statusDetailCode: null, updatedAtMs: now - 2000,
      diagnosisJson: JSON.stringify({ code: 'members_only', category: 'auth', severity: 'fatal', component: 'yt-dlp', fixActionCode: 'extract_cookie', retry: { policy: 'after_fix', maxAttempts: 1, baseSeconds: 0 }, exitCode: 1, phase: 'extract', rulesVersion: 1, overrideTitle: null, overrideMessage: null, extraNoteCodes: [], events: [], routeFailures: [{ identity: 'guest', core: 'stable', code: 'members_only' }, { identity: 'account', core: 'stable', code: 'members_only' }], rawTail: 'ERROR: [youtube] Qx9Mmbr01Za: Join this channel to get access to members-only content like this video.' }),
    }),
    task({ id: 'lofot08xxxx', title: 'Lofoten from Above', status: 'attention_needed', statusDetailCode: 'quality_restricted', updatedAtMs: now - 2500 }),
    task({
      id: 'reine04xxxx', title: 'Reine at Blue Hour', status: 'failed', statusDetailCode: null, updatedAtMs: now - 3000,
      diagnosisJson: JSON.stringify({ code: 'ytdlp_outdated', category: 'toolchain', severity: 'recoverable', component: 'yt-dlp', fixActionCode: 'update_component', retry: { policy: 'after_fix', maxAttempts: 1, baseSeconds: 0 }, exitCode: 1, phase: 'download', rulesVersion: 1, overrideTitle: null, overrideMessage: null, extraNoteCodes: ['companion_ytdlp_outdated'], events: [], rawTail: 'yt-dlp 2026.10.24\nERROR: [youtube] Reine01: Requested format is not available. Use --list-formats for a list of available formats' }),
    }),
    task({ id: 'aurfc05xxxx', title: 'Aurora Forecast Explained', status: 'completed', totalBytes: 1.24e9, completedAtMs: now - 2 * 3600_000, updatedAtMs: now - 2 * 3600_000, artifacts: [{ id: 1, taskId: 'aurfc05xxxx', kind: 'primary_media', fullPath: `${MOCK_DOWNLOAD_DIR}\\Aurora Forecast Explained.mkv`, sizeBytes: 1.24e9, volumeSerial: null, fileIndexHigh: null, fileIndexLow: null, existsOnDisk: true, recordedAtUtc: new Date(now - 7200_000).toISOString() }] }),
    task({ id: 'kvalv06xxxx', title: 'Kvalvika Beach Hike', status: 'completed', totalBytes: 5.6e8, completedAtMs: now - 27 * 3600_000, updatedAtMs: now - 27 * 3600_000, artifacts: [{ id: 2, taskId: 'kvalv06xxxx', kind: 'primary_media', fullPath: `${MOCK_DOWNLOAD_DIR}\\Kvalvika Beach Hike.mp4`, sizeBytes: 5.6e8, volumeSerial: null, fileIndexHigh: null, fileIndexLow: null, existsOnDisk: true, recordedAtUtc: new Date(now - 27 * 3600_000).toISOString() }] }),
    task({ id: 'codse07xxxx', title: 'Cod Season', status: 'completed', totalBytes: 3.3e8, completedAtMs: now - 5 * 86400_000, updatedAtMs: now - 5 * 86400_000, artifacts: [{ id: 3, taskId: 'codse07xxxx', kind: 'primary_media', fullPath: `${MOCK_DOWNLOAD_DIR}\\Cod Season.webm`, sizeBytes: 3.3e8, volumeSerial: null, fileIndexHigh: null, fileIndexLow: null, existsOnDisk: false, recordedAtUtc: new Date(now - 5 * 86400_000).toISOString() }] }),
  ]
}

export function initialNotifications(): NotificationRecord[] {
  const now = Date.now()
  return [
    { id: 1, severity: 'warning', messageCode: 'task_attention_needed', parameters: { title: 'Members-only Q&A from the Cabin', taskId: 'mbrqa03xxxx' }, isRead: false, createdAtUtc: new Date(now - 20 * 60_000).toISOString() },
    { id: 4, severity: 'warning', messageCode: 'quality_shelved', parameters: { count: '1' }, isRead: false, createdAtUtc: new Date(now - 60 * 60_000).toISOString() },
    { id: 2, severity: 'info', messageCode: 'tool_update_available', parameters: { tool: 'yt-dlp', version: '2026.11.12' }, isRead: false, createdAtUtc: new Date(now - 4 * 3600_000).toISOString() },
    { id: 3, severity: 'info', messageCode: 'task_completed', parameters: { title: 'Aurora Forecast Explained', taskId: 'aurfc05xxxx' }, isRead: true, createdAtUtc: new Date(now - 26 * 3600_000).toISOString() },
  ]
}

export function initialLogs(): TraceLogEntry[] {
  const base = Date.now() - 600_000
  const rows: [string, TraceLogEntry['level'], string, string | null][] = [
    ['download', 'info', 'Task aurfc05xxxx committed: Aurora Forecast Explained.mkv', 'aurfc05xxxx'],
    ['postprocess', 'info', 'Merging streams with ffmpeg', 'aurfc05xxxx'],
    ['extract.attempt_failed', 'warning', '[exit=1][network] WARNING: [youtube] Retrying timed out request (attempt 1/3)', 'mbrqa03xxxx'],
    ['extract.failed', 'error', '[members_only] ERROR: [youtube] Qx9Mmbr01Za: Join this channel to get access to members-only content like this video.', 'mbrqa03xxxx'],
    ['download.failed', 'error', '[exit=1][ytdlp_outdated] yt-dlp 2026.10.24\nWARNING: [youtube] Some tv client formats were skipped\nERROR: [youtube] Reine01: Requested format is not available. Use --list-formats for a list of available formats', 'reine04xxxx'],
    ['queue', 'info', 'Enqueued 3 tasks', null],
  ]
  return rows.map(([category, level, message, taskId], i) => ({
    seq: i + 1,
    timestampUtc: new Date(base + i * 60_000).toISOString(),
    level,
    sessionId: 'mock',
    flowId: null,
    taskId,
    runId: null,
    attemptId: null,
    category,
    message,
  }))
}
