export interface Run {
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
    dataRowName?: string
    error?: string
    responseBody: unknown
    assertions: { passed: boolean; message?: string; error?: string; actual: unknown }[]
  }[]
}
