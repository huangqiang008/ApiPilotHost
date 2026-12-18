import { request } from './http'
import type { McpConfig } from '../types'
export const getMcpConfig = () => request<McpConfig>('mcp/config')
export const setMcpConfig = (enabled: boolean) =>
  request<McpConfig>('mcp/config', 'PUT', { enabled })
