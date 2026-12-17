import type { Schema } from '../types'
export interface Field {
  name: string
  schema?: Schema
  required?: boolean
  description?: string
}
// 解析单条引用链时保留引用位置的描述和约束。跨字段的递归另由组件限制深度。
export function resolveSchema(schema: Schema | undefined, schemas: Record<string, Schema>) {
  const seen = new Set<string>()
  let current = schema
  while (current?.$ref) {
    const key = current.$ref.split('/').pop()!
    if (seen.has(key) || !Object.hasOwn(schemas, key)) break
    seen.add(key)
    const local = { ...current }
    delete local.$ref
    current = { ...schemas[key], ...local }
  }
  return current
}
export function children(schema?: Schema) {
  const fields: Field[] = []
  if (!schema) return fields
  for (const [name, child] of Object.entries(schema.properties || {}))
    fields.push({ name, schema: child, required: schema.required?.includes(name) })
  if (schema.items) fields.push({ name: '[]', schema: schema.items })
  if (typeof schema.additionalProperties === 'object' && schema.additionalProperties)
    fields.push({ name: '<任意属性>', schema: schema.additionalProperties })
  for (const key of ['allOf', 'oneOf', 'anyOf'] as const)
    schema[key]?.forEach((child, i) => fields.push({ name: key + '[' + (i + 1) + ']', schema: child }))
  return fields
}
