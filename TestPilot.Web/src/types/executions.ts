import type { Named } from './common'
import type { Run } from './results'
export interface Execution extends Named {
  persistencePending?: boolean
  status: string
  error?: string
  run?: Run
  suiteRun?: { items: { name: string; status: string; runId?: string }[] }
}
