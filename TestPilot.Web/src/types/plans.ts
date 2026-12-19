import type { Named } from './common'
import type { Api } from './catalog'
export interface Parameter {
  name: string
  description: string
  type?: string
  choices?: unknown[]
  value: unknown
}
export interface Step extends Named {
  resource?: { name: string; idVariable: string; policy: string; cleanupStepId?: string }
  apiId: string
  apiSnapshot?: Api
  input: Record<string, unknown>
  kind: string
  authRole?: string
  scenario?: string
  preScript?: string
  postScript?: string
  alwaysRun: boolean
  poll?: unknown
  instructions?: string
  extract: { name: string; jsonPath: string }[]
  assertions: { message?: string; kind: string; path?: string; operator: string; expected: unknown }[]
}
export interface DataRow extends Named {
  enabled: boolean
  goal: string
  evidence: string
  values: Record<string, unknown>
  assertions: Record<string, Step['assertions']>
  pendingConfirmations: string[]
  allowInvalidInputSteps: string[]
}
export interface Plan extends Named {
  category: string
  description: string
  parameters: Parameter[]
  environmentId: string
  steps: Step[]
  generationId?: string
  dataRowsVersion?: number
  dataRows: DataRow[]
  design?: {
    scenario: string
    preconditions: string
    operations: string
    expectedResult: string
    basis: string
    pendingConfirmations: string[]
  }
}
export interface Generation {
  planCount: number
  id: string
  goal: string
  summary: string
  mode: string
  createdAt: string
  gaps: { scenario: string; reason: string; impact: string }[]
  sources: { id: string; location: string; version?: string; kind: string; excerpt: string }[]
}
