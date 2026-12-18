import type { Api, Parameter, Schema } from '../types'
import { resolveSchema } from './schema'

export type DebugTab = 'params' | 'headers' | 'body'
export interface DebugField extends Parameter {
  section: 'path' | 'query' | 'headers' | 'cookies' | 'body'
  required: boolean
  tab: DebugTab
}
export const locationNames = {
  path: '路径',
  query: '查询',
  headers: '请求头',
  cookies: 'Cookie',
  body: '请求体',
}
export const debugLimits = { maxFileBytes: 50_000_000, maxPreparationBytes: 100_000_000 }

export function debugModel(api: Api, schemas: Record<string, Schema>) {
  const media = api.requestContentType?.split(';')[0]?.trim().toLowerCase() || 'application/json'
  const multipart = media === 'multipart/form-data'
  const encoded = media === 'application/x-www-form-urlencoded'
  const binary = media === 'application/octet-stream'
  const plain = media === 'text/plain'
  const fields: DebugField[] = []
  function add(
    section: DebugField['section'],
    name: string,
    required: boolean,
    schema?: Schema,
    description?: string,
  ) {
    const s = resolveSchema(schema, schemas)
    const type =
      section === 'body' && (binary || (multipart && s?.format === 'binary'))
        ? 'file'
        : s?.type || (s?.properties ? 'object' : s?.items ? 'array' : 'string')
    const sample = s?.example ?? s?.examples?.[0]
    fields.push({
      section,
      name,
      required,
      type,
      choices: s?.enum,
      value: null,
      tab:
        section === 'body' ? 'body' : section === 'headers' || section === 'cookies' ? 'headers' : 'params',
      description:
        description ||
        s?.description ||
        (sample != null && typeof sample !== 'object' ? '例如 ' + sample : ''),
    })
  }
  for (const p of api.parameters || []) {
    const section = p.in === 'header' ? 'headers' : p.in === 'cookie' ? 'cookies' : p.in
    if (
      section === 'headers' &&
      /^(content-type|host|content-length|transfer-encoding|connection)$/i.test(p.name)
    )
      continue
    if (section === 'path' || section === 'query' || section === 'headers' || section === 'cookies')
      add(section, p.name, p.required || section === 'path', p.schema, p.description)
  }

  // 只展开请求体的第一层。嵌套对象、数组留给 JSON 编辑器，循环引用不会无限生成控件。
  const properties = new Map<string, Schema>()
  const required = new Set<string>()
  const seen = new Set<Schema>()
  function collect(node?: Schema) {
    if (!node || seen.has(node)) return
    seen.add(node)
    const schema = resolveSchema(node, schemas)
    schema?.allOf?.forEach(collect)
    for (const [key, value] of Object.entries(schema?.properties || {})) properties.set(key, value)
    schema?.required?.forEach((key) => required.add(key))
  }
  if (binary) add('body', 'file', !!api.requestBodyRequired, api.requestSchema)
  else if (!plain) {
    collect(api.requestSchema)
    for (const [name, schema] of properties) add('body', name, required.has(name), schema)
  }
  return {
    fields,
    media,
    binary,
    plain,
    canEditJson: !multipart && !encoded && !binary && !plain,
    hasBody: !!(
      api.requestContentType ||
      api.requestSchema ||
      api.requestBodyRequired ||
      /^(POST|PUT|PATCH)$/i.test(api.method)
    ),
  }
}

export function inheritedHeader(field: DebugField, headers: Record<string, string>) {
  return (
    field.section === 'headers' &&
    Object.entries(headers).some(
      ([name, value]) => name.toLowerCase() === field.name.toLowerCase() && value.trim(),
    )
  )
}

export function fieldValues(fields: DebugField[], section: DebugField['section']) {
  return Object.fromEntries(
    fields.filter((f) => f.section === section && f.value != null).map((f) => [f.name, f.value]),
  )
}

export function readJson(text: string) {
  try {
    return JSON.parse(text)
  } catch {
    throw Error('请求体不是有效的 JSON，请检查引号、括号和逗号。')
  }
}
