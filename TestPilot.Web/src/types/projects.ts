import type { Named } from './common'
export interface Project extends Named {
  active: boolean
  revision: string
  apiCount: number
  planCount: number
  runCount: number
  sourcePath?: string
  sourceMode?: 'client' | 'server'
  dataDirectory?: string
}
