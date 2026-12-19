import type { Environment, Kind } from './index'

export interface SaveProjectRequest {
  name: string
  sourcePath?: string | null
}
export type SaveEnvironmentRequest = Omit<Environment, 'id'>
interface Revision {
  projectId: string
  revision: string
}
export type StartExecutionRequest = Revision &
  (
    | { kind: 'plan'; targetId: string; dataRowIds?: string[] }
    | { kind: 'batch'; planIds: string[]; selections?: Record<string, string[]>; mode?: string }
  )
interface PreparationValues {
  revision: string
  environmentId: string
  values: Record<string, unknown>
}
interface PreparationVersion {
  projectId: string
  environmentRevision: string
}
export type SavePreparationRequest = PreparationVersion &
  PreparationValues & { authRoles: Record<string, string> }
export type SavePreparationsRequest = PreparationVersion & {
  items: (PreparationValues & { planId: string })[]
}
export interface CleanupRequest {
  projectId: string
  kind: Kind
  ids: string[]
  generationIds: string[]
  all: boolean
}
