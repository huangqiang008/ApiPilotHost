import { request, part, apiBase } from './http'
import type { Overview, Run } from '../types'
export const getOverview = () => request<Overview>('results/overview')
export const getRun = (id: string, projectId: string) =>
  request<Run>('runs/' + part(id) + '?projectId=' + part(projectId))
export const reportUrl = (id: string) => apiBase + '/runs/' + part(id) + '/report?format=html'
