import type { Named } from './common'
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
