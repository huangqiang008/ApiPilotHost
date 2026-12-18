import { request, part, apiBase } from './http'
import type { Overview, Run } from '../types'
export const getOverview = (projectId: string) =>
  request<Overview>('results/overview?projectId=' + part(projectId))
export const getRun = (id: string, projectId: string) =>
  request<Run>('runs/' + part(id) + '?projectId=' + part(projectId))
export const reportUrl = (id: string, projectId: string) =>
  apiBase + '/runs/' + part(id) + '/report?format=html&projectId=' + part(projectId)
