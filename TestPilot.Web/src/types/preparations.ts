import type { Api, Schema } from './catalog'
import type { EnvironmentOption } from './environments'
import type { Parameter, Plan } from './plans'
export interface Limits {
  maxFileBytes: number
  maxPreparationBytes: number
}
export interface PreparationBase extends Limits {
  projectId: string
  environmentRevision: string
  environments: EnvironmentOption[]
}
export interface Readiness {
  errors: string[]
  unsupported: string[]
  inheritedHeaders: Record<string, string>
  revision: string
}
export interface Preparation extends PreparationBase, Readiness {
  referencedApis: Api[]
  executionRevision: string
  plan: Plan
}
export interface ParameterSource {
  apiId: string
  body: unknown
  requestSchema?: Schema
}
export interface InputItem extends Readiness {
  dataRows: Plan['dataRows']
  dataRowsVersion?: number
  origins?: import('./results').Origin[]
  parameterSources: ParameterSource[]
  planId: string
  name: string
  category: string
  environmentId: string
  parameters: Parameter[]
  pendingConfirmations: string[]
}
export interface Preparations extends PreparationBase {
  items: InputItem[]
}
export interface InputDraft extends InputItem {
  dirty: Set<string>
  environmentChanged: boolean
}
