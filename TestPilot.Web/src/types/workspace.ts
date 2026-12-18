import type { Environment } from './environments'
import type { Schema, Api } from './catalog'
import type { Plan, Generation } from './plans'
import type { Run } from './results'
import type { Execution } from './executions'
export interface Workspace {
  environmentRevision: string
  projectId: string
  apis: Api[]
  schemas: Record<string, Schema>
  plans: Plan[]
  generations: Generation[]
  runs: Run[]
  environments: Environment[]
  executions: Execution[]
}
