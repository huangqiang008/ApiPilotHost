import type { Named } from './common'
import type { Run } from './results'
export interface Execution extends Named {
  persistencePending?: boolean
  status: string
  error?: string
  run?: Run
  suiteRun?: {
    id: string
    coverage: { status: string; diagnostic?: string }
    items: { name: string; status: string; runId?: string }[]
  }
}
