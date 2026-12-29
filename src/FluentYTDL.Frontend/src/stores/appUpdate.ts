// Updates of the program itself. Every answer and every push is the whole state.
import { create } from 'zustand'
import { APP_UPDATE_PUSH_TOPIC, type AppUpdateState, type CheckAppUpdateRequest } from '@/contracts/generated'
import { invokeCommand, onHostPush } from '@/services/hostBridge'

export const useAppUpdateStore = create<{ update: AppUpdateState | null }>(() => ({ update: null }))

onHostPush<AppUpdateState>(APP_UPDATE_PUSH_TOPIC, (update) => useAppUpdateStore.setState({ update }))

async function run<T>(command: string, payload?: T): Promise<void> {
  const update = await invokeCommand<T | undefined, AppUpdateState>(command, payload, { timeoutMs: 0 })
  useAppUpdateStore.setState({ update })
}

/** Uses the result of the last 24 hours unless `force`. */
export const checkAppUpdate = (force: boolean) => run<CheckAppUpdateRequest>('app_update.check', { force })

export const prepareAppUpdate = () => run('app_update.prepare')

export const cancelAppUpdate = () => run('app_update.cancel')

/** Closes the program. The host refuses while something is running. */
export const restartToUpdate = () => run('app_update.restart')
