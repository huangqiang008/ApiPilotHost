import type { CleanupRequest } from '../types/requests'
import { request } from './http'
export const deleteItems = (data: CleanupRequest) =>
  request<{ deleted: number; deletedGenerations: number }>('maintenance/delete', 'POST', data)
