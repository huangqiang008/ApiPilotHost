import type { FormInstance } from 'element-plus'
import type { Limits, Parameter, Plan, Schema, Workspace } from '../types'
import { resolveSchema } from './schema'
import { json } from './display'
export function fileInfo(v: unknown) {
  if (v && typeof v === 'object' && 'fileName' in v && ('base64' in v || 'storedFile' in v))
    return v as { fileName: string; base64?: string }
}
// 完整占位符保留原类型。拼接在其他文字中的变量始终按文本处理。
export function parameterType(p: Parameter, plan: Plan | undefined, ws: Workspace) {
  if (p.type && p.type !== 'auto') return p.type
  if (fileInfo(p.value)) return 'file'
  if (p.value != null) return Array.isArray(p.value) ? 'array' : typeof p.value
  function find(node: unknown, schema?: Schema): string | undefined {
    const resolved = resolveSchema(schema, ws.schemas)
    if (node === '{{' + p.name + '}}') return resolved?.format === 'binary' ? 'file' : resolved?.type
    if (node && typeof node === 'object')
      for (const [key, v] of Object.entries(node)) {
        const type = find(v, Array.isArray(node) ? resolved?.items : resolved?.properties?.[key])
        if (type) return type
      }
  }
  for (const step of plan?.steps ?? []) {
    const api = step.apiSnapshot ?? ws.apis.find((a) => a.id === step.apiId)
    const type = find(step.input?.body, api?.requestSchema)
    if (type) return type
  }
  return 'string'
}
export function parseValue(raw: string, p: Parameter, type: string): unknown {
  if (!raw) return null
  // 可选项用下标回查，避免将数字、布尔值和同名字符串混淆。
  const value = p.choices?.length
    ? p.choices[Number(raw)]
    : ['boolean', 'number', 'integer', 'object', 'array'].includes(type)
      ? JSON.parse(raw)
      : raw
  if (
    value === undefined ||
    (type === 'integer' && !Number.isInteger(value)) ||
    (type === 'number' && !Number.isFinite(value)) ||
    (type === 'boolean' && typeof value !== 'boolean') ||
    (type === 'array' && !Array.isArray(value)) ||
    (type === 'object' && (!value || Array.isArray(value) || typeof value !== 'object'))
  )
    throw Error('参数类型不匹配')
  return value
}
export function validateSize(payload: unknown, limits: Limits) {
  if (new Blob([JSON.stringify(payload)]).size > (limits.maxPreparationBytes ?? 100000000))
    throw Error('本次输入总量超过100MB，请按计划分次保存或减少文件大小')
}
export async function validateFields(form: FormInstance, fields?: string[]) {
  if (fields && !fields.length) return
  const valid = await form.validateField(fields, () => {})
  if (!valid) throw Error('请修正执行参数')
}
// 只展示文件名。嵌套数组也按路径脱敏，模板引用保留给维护者追踪依赖。
export function inputRows(input: unknown) {
  const rows: { path: string; display: string }[] = []
  function walk(node: unknown, path: string) {
    const file = fileInfo(node)
    if (!file && node && typeof node === 'object' && Object.keys(node).length) {
      for (const [key, value] of Object.entries(node)) walk(value, path ? path + '.' + key : key)
      return
    }
    if (!path && !file) return
    const sensitive = /token|password|secret|authorization|cookie|base64/i.test(path)
    const variable = typeof node === 'string' && /^\{\{[^{}]+\}\}$/.test(node)
    const display =
      file?.fileName ?? (sensitive && !variable ? '••••••' : typeof node === 'string' ? node : json(node))
    rows.push({ path, display })
  }
  walk(input, '')
  return rows
}
