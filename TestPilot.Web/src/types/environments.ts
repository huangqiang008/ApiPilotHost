import type { Named } from './common'
export interface Role {
  role: string
  token: string
  prefix: string
  headerName: string
}
export interface LoginSettings {
  apiId: string
  tokenPath: string
  successPath?: string | null
  successValue?: string | null
  headerName: string
  prefix: string
  lifetimeMinutes: number
}
export interface Authentication {
  noDefault: boolean
  exemptApiIds: string[]
  login?: (LoginSettings & { roles: string[] }) | null
}
export interface Environment extends Named {
  baseUrl: string
  headers: Record<string, string>
  variables: Record<string, string>
  roleCredentials: Role[]
  authentication?: Authentication | null
  signing?: {
    pathPrefix: string
    excludedSuffix: string
    headerNames: string[]
    script: string
    hasSecret: boolean
  } | null
}
// 执行准备仅返回角色名称和填写状态，不能从这里获取真实凭据。
export interface EnvironmentOption extends Named {
  baseUrl: string
  roleCredentials?: { role: string; hasToken: boolean }[]
}
