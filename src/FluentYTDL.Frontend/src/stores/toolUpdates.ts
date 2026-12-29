// The commands of the component list. Every answer and every push is the state of all components (see useAppStore.toolUpdates).
import type {
  CheckToolUpdatesRequest,
  StartToolUpdatesRequest,
  ToolUpdateState,
  ToolUpdatesSnapshot,
  ToolUpdateTarget,
} from '@/contracts/generated'
import { invokeCommand } from '@/services/hostBridge'
import { useAppStore } from './useAppStore'

/** FFmpeg takes minutes on a slow line, and the host itself notices when a download stops moving. */
const NO_TIMEOUT = { timeoutMs: 0 }

async function run<T>(command: string, payload: T): Promise<ToolUpdatesSnapshot> {
  const toolUpdates = await invokeCommand<T, ToolUpdatesSnapshot>(command, payload, NO_TIMEOUT)
  useAppStore.setState({ toolUpdates })
  return toolUpdates
}

/** Uses results of the last 24 hours unless `force`. */
export const checkToolUpdates = (force: boolean) => run<CheckToolUpdatesRequest>('toolchain.check_updates', { force })

/** No targets: everything that has an update. */
export const startToolUpdates = (targets: readonly ToolUpdateTarget[] = []) =>
  run<StartToolUpdatesRequest>('toolchain.start_updates', { targets: [...targets], wait: false })

export const cancelToolUpdate = (target: ToolUpdateTarget) => run<ToolUpdateTarget>('toolchain.cancel_update', target)

/** Updates one component and answers when that ended, well or not. */
export async function updateToolAndWait(target: ToolUpdateTarget): Promise<ToolUpdateState | undefined> {
  const { items } = await run<StartToolUpdatesRequest>('toolchain.start_updates', { targets: [target], wait: true })
  return items.find((i) => i.target.kind === target.kind && i.target.ytDlpCore === target.ytDlpCore)
}
