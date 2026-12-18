export interface BatchItem {
  planId: string
  name: string
  category: string
  environment: string
  steps: number
  errors: string[]
}
export interface Batch {
  projectId: string
  revision: string
  items: BatchItem[]
}
