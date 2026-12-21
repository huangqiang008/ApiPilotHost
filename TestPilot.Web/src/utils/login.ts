import type { Environment, LoginSettings } from '../types'
import type { DebugField } from './apiDebug'

export function loginDraft(e: Environment) {
  const login = e.authentication?.login
  const settings: LoginSettings = {
    apiId: login?.apiId ?? '',
    tokenPath: login?.tokenPath ?? '$.data.token',
    successPath: login?.successPath ?? '',
    successValue: login?.successValue ?? '',
    headerName: login?.headerName ?? 'token',
    prefix: login?.prefix ?? '',
    lifetimeMinutes: login?.lifetimeMinutes ?? 120,
  }
  return { settings, exempt: [...(e.authentication?.exemptApiIds || [])] }
}

export function loginAccount(e?: Environment, role = '') {
  const saved = e?.authentication?.login?.roles.includes(role) ?? false
  return { automatic: saved, saved, raw: false, json: '', values: {} as Record<string, string> }
}
export type Account = ReturnType<typeof loginAccount>
export const fieldKey = (f: DebugField) => f.section + '.' + f.name

export function accountInput(account: Account, fields: DebugField[]) {
  if (account.raw || !fields.length) {
    if (!account.json.trim() && account.saved) return null
    try {
      const input = JSON.parse(account.json)
      if (input && typeof input === 'object' && !Array.isArray(input)) return input
    } catch {
      /* 避免原始解析错误回显账号信息 */
    }
    throw Error('登录参数须为 JSON 对象')
  }
  const input: Record<string, Record<string, unknown>> = {}
  for (const field of fields) {
    const value = account.values[fieldKey(field)]
    if (!value) continue
    const section = (input[field.section] ??= Object.create(null))
    try {
      section[field.name] = field.type === 'string' ? value : JSON.parse(value)
    } catch {
      throw Error('请检查登录字段 ' + field.name + ' 的数据类型')
    }
  }
  if (Object.keys(input).length === 0 && account.saved) return null
  return input
}
