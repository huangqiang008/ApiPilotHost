export interface BatchItem {
  planId: string
  name: string
  category: string
  environment: string
  steps: number
  dataRows: { id: string; name: string; errors: string[] }[]
  errors: string[]
}
export interface Batch {
  projectId: string
  coverageTarget?: string
  diagnostic?: string
  revision: string
  items: BatchItem[]
}
