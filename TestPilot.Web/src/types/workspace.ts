import type { Environment } from './environments'
import type { Schema, Api } from './catalog'
import type { Generation } from './plans'
import type { Execution } from './executions'
export interface Workspace {
  environmentRevision: string
  projectId: string
  apis: Api[]
  schemas: Record<string, Schema>
  generations: Generation[]
  environments: Environment[]
  executions: Execution[]
}
