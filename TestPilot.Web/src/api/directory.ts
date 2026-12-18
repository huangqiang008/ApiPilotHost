import { request } from './http'
import type { Api, Kind } from '../types'

export type DirectoryKind = Kind
export interface DirectoryFilter {
  projectId: string
  kind: DirectoryKind
  search?: string
  status?: string
  from?: string
  until?: string
  generationId?: string
  category?: string
}
export interface Group {
  name: string
  total: number
  failed: number
}
export interface Entry {
  id: string
  name: string
  category: string
  method?: string
  path?: string
  stepCount: number
  unsupported: boolean
  startedAt: string
  elapsedMs: number
  status: string
}
interface Response {
  total: number
  groups: Group[]
  items: Entry[]
  ids: string[]
}
export function directory(filter: DirectoryFilter, mode: 'groups' | 'page' | 'ids', offset = 0) {
  const params = new URLSearchParams({ mode, offset: String(offset) })
  for (const [key, value] of Object.entries(filter)) if (value) params.set(key, value)
  return request<Response>('directory?' + params)
}

export function apiDetail(projectId: string, apiId: string) {
  const params = new URLSearchParams({ projectId, kind: 'apis', mode: 'detail' })
  if (apiId) params.set('apiId', apiId)
  return request<{ api?: Api }>('directory?' + params)
}

export function runWindow(time: string) {
  if (time === 'all') return {}
  const from = new Date(),
    until = new Date(from)
  from.setHours(0, 0, 0, 0)
  from.setDate(from.getDate() - Number(time) + 1)
  until.setHours(24, 0, 0, 0)
  return { from: from.toISOString(), until: until.toISOString() }
}
