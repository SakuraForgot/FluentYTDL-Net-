// Plays an update of the program for the preview without a host. `?appUpdate=failed` shows one that was taken back.
import { APP_UPDATE_PUSH_TOPIC, type AppSettings, type AppUpdateState } from '../../contracts/generated'

const MB = 1_000_000
const SIZE = 62 * MB

export function createMockAppUpdate(settings: () => AppSettings, push: (topic: string, data: unknown) => void) {
  let timer: number | undefined
  let state: AppUpdateState = {
    phase: 'idle', checking: false, checkedAtUtc: null, release: null, skipped: false, downloadedBytes: 0, totalBytes: null,
    speedBytesPerSec: null, errorCode: null, errorParameters: null, lastFailure: null,
  }

  const snapshot = (): AppUpdateState => ({ ...state, skipped: state.release !== null && state.release.version === settings().skippedAppVersion })

  function change(next: Partial<AppUpdateState>): AppUpdateState {
    state = { ...state, ...next }
    push(APP_UPDATE_PUSH_TOPIC, snapshot())
    return snapshot()
  }

  return {
    settingsChanged: () => change({}),
    async run(command: string): Promise<AppUpdateState> {
      switch (command) {
        case 'app_update.check':
          if (state.phase !== 'idle' && state.phase !== 'failed') return snapshot()
          change({ checking: true, phase: 'idle', errorCode: null })
          await new Promise((r) => window.setTimeout(r, 500))
          return change({
            checking: false,
            checkedAtUtc: new Date().toISOString(),
            lastFailure: new URLSearchParams(window.location.search).get('appUpdate') === 'failed'
              ? { version: '4.0.1', reason: 'did_not_start', atUtc: new Date().toISOString() }
              : null,
            release: {
              version: '4.0.1', pageUrl: 'https://example.invalid/release', publishedAtUtc: '2026-12-29T02:00:00Z',
              notes: '## 新增\n- 软件可以自己更新\n- 更新失败会自动换回旧版本\n\n## 修复\n- 欢迎引导不再重复弹出',
              package: { downloadUrl: 'https://example.invalid/update.zip', fileName: 'update.zip', size: SIZE, sha256: '0'.repeat(64) },
            },
          })
        case 'app_update.prepare': {
          let bytes = 0
          timer = window.setInterval(() => {
            bytes += 3 * MB
            if (bytes < SIZE) return void change({ downloadedBytes: bytes, speedBytesPerSec: 12 * MB })
            if (bytes < SIZE + 9 * MB) return void change({ phase: 'verifying' })
            window.clearInterval(timer)
            change({ phase: 'ready' })
          }, 250)
          return change({ phase: 'downloading', downloadedBytes: 0, totalBytes: SIZE, errorCode: null })
        }
        case 'app_update.cancel':
          window.clearInterval(timer)
          return change({ phase: 'idle' })
        default:
          return change({ phase: 'restarting' })
      }
    },
  }
}
