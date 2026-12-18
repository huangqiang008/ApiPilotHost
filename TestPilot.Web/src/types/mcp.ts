export interface McpConfig {
  enabled: boolean
  endpoint?: string
  canManage?: boolean
  canLogout?: boolean
  configuration?: Record<string, string>
  isLan?: boolean
  lanConfiguration?: Record<string, string>
  message?: string
}
