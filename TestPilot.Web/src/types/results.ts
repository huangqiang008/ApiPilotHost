export interface Run {
  scope?: {
    planRevision: string
    environmentRevision: string
    batchId?: string
    partial: boolean
    enabledRows: number
    mode: string
  }
  dataRows: { id: string; name: string; status: string; elapsedMs: number }[]
  summaryOnly?: boolean
  id: string
  planId: string
  planName: string
  startedAt: string
  elapsedMs: number
  status: string
  passed: boolean
  planCategory?: string | null
  environmentId?: string
  environmentName?: string
  totalSteps: number
  currentStepName?: string
  steps: {
    name: string
    passed: boolean
    skipped: boolean
    statusCode?: number
    method: string
    url: string
    elapsedMs: number
    authRole?: string
    dataRowId?: string
    dataRowName?: string
    error?: string
    responseBody: unknown
    assertions: {
      passed: boolean
      message?: string
      error?: string
      actual: unknown
      expected?: unknown
      path?: string
      kind?: string
      operator?: string
    }[]
  }[]
}
