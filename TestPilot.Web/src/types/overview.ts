export interface OverviewItem {
  planId: string
  name: string
  category: string
  status: string
  startedAt?: string
  environmentName?: string
  environmentId?: string
  runId?: string
  reportAvailable: boolean
  errors: string[]
}
export interface Overview {
  projectId: string
  total: number
  counts: Record<string, number>
  items: OverviewItem[]
}
