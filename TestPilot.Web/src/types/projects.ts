import type { Named } from './common'
export interface Project extends Named {
  sourcePath?: string
  dataDirectory?: string
}
