export interface Origin {
  stepId: string
  rowId?: string
  location: string
  name: string
  source: string
  sourceStep?: string
  path?: string
  state: string
}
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
  unexecuted?: {
    rowId?: string
    stepId: string
    checklist: { index: number; groupName?: string; pointIds: string[]; sourceIds: string[] }[]
  }[]
  steps: {
    stepId?: string
    origins?: Origin[]
    checklist?: { index: number; groupName?: string; pointIds: string[]; sourceIds: string[] }[]
    assertionGroups?: { name: string; indexes: number[]; passed: number; failed: number; pending: number }[]
    name: string
    passed: boolean
    skipped: boolean
    statusCode?: number
    method: string
    url: string
    requestSent?: boolean
    attempts?: number
    request?: {
      headers: Record<string, string>
      path: Record<string, string>
      query: Record<string, string | string[]>
      cookies: Record<string, string>
      body: unknown
    }
    elapsedMs: number
    authRole?: string
    dataRowId?: string
    dataRowName?: string
    error?: string
    responseBody: unknown
    assertions: {
      groupName?: string
      assertionIndex?: number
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
