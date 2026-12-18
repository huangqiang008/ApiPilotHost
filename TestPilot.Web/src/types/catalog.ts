import type { Named } from './common'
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
  requestBodyRequired?: boolean
  requestContentType?: string
  requestSchema?: Schema
  responses?: Record<string, { description?: string; content?: Record<string, Media> }>
}
