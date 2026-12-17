export interface Named {
  id: string
  name: string
}
export interface Project extends Named {
  sourcePath?: string
  dataDirectory?: string
}
export interface Role {
  role: string
  token: string
  prefix: string
  headerName: string
}
export interface Environment extends Named {
  baseUrl: string
  headers: Record<string, string>
  variables: Record<string, string>
  roleCredentials: Role[]
}
// 执行准备仅返回角色名称和填写状态，不能从这里获取真实凭据。
export interface EnvironmentOption extends Named {
  baseUrl: string
  roleCredentials?: { role: string; hasToken: boolean }[]
}
export interface Schema {
  $ref?: string
  type?: string
  items?: Schema
  properties?: Record<string, Schema>
  required?: string[]
  oneOf?: Schema[]
  anyOf?: Schema[]
  allOf?: Schema[]
  additionalProperties?: boolean | Schema
  title?: string
  format?: string
  description?: string
  nullable?: boolean
  enum?: unknown[]
  example?: unknown
  examples?: unknown[]
  default?: unknown
  'x-apiverify-description-reference'?: boolean
}
interface Media {
  schema?: Schema
  example?: unknown
  examples?: Record<string, { value: unknown }>
}
export interface Api extends Named {
  method: string
  path: string
  description: string
  group: string
  notes?: string
  parameters: { name: string; in: string; schema?: Schema; description?: string; required: boolean }[]
  requestSchema?: Schema
  responses?: Record<string, { description?: string; content?: Record<string, Media> }>
}
export interface Parameter {
  name: string
  description: string
  type?: string
  choices?: unknown[]
  value: unknown
}
export interface Step extends Named {
  apiId: string
  apiSnapshot?: Api
  input: Record<string, unknown>
  kind: string
  authRole?: string
  scenario?: string
  preScript?: string
  postScript?: string
  alwaysRun: boolean
  poll?: unknown
  instructions?: string
  extract: { name: string; jsonPath: string }[]
  assertions: { message?: string; kind: string; path?: string; operator: string; expected: unknown }[]
}
export interface Plan extends Named {
  category: string
  description: string
  parameters: Parameter[]
  environmentId: string
  steps: Step[]
  generationId?: string
  dataRows?: unknown[]
  design?: {
    scenario: string
    preconditions: string
    operations: string
    expectedResult: string
    basis: string
    pendingConfirmations: string[]
  }
}
export interface Generation {
  id: string
  goal: string
  summary: string
  mode: string
  createdAt: string
  gaps: { scenario: string; reason: string; impact: string }[]
  sources: { id: string; location: string; version?: string; kind: string; excerpt: string }[]
}
export interface Run {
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
  steps: {
    name: string
    passed: boolean
    skipped: boolean
    statusCode?: number
    method: string
    url: string
    elapsedMs: number
    authRole?: string
    dataRowName?: string
    error?: string
    responseBody: unknown
    assertions: { passed: boolean; message?: string; error?: string; actual: unknown }[]
  }[]
}
export interface Execution extends Named {
  persistencePending?: boolean
  status: string
  error?: string
  run?: Run
  suiteRun?: { items: { name: string; status: string; runId?: string }[] }
}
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
export interface McpConfig {
  enabled: boolean
  canManage?: boolean
  configuration?: Record<string, string>
  message?: string
}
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
  executionRevision: string
  plan: Plan
}
export interface InputItem extends Readiness {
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
export type Kind = 'apis' | 'plans' | 'runs'
export type View = Kind | 'overview' | 'settings' | 'mcp'
export type Panel = 'detail' | 'generate' | 'generation' | 'batch' | 'inputs' | 'cleanup'
