import { request, part } from './http'
import type { Execution, Batch, Run } from '../types'
import type { StartExecutionRequest } from '../types/requests'
export const getBatch = (projectId: string) =>
  request<Batch>('executions/batch-preparation?projectId=' + part(projectId))
export const checkBatch = (data: StartExecutionRequest) =>
  request<Batch>('executions/batch-check', 'POST', data)
export const validateRows = (projectId: string, id: string, rows: string[]) =>
  request<{
    revision: string
    errors: string[]
    totalSteps: number
    scope: { planRevision: string; environmentRevision: string }
  }>('plans/' + part(id) + '/validate?projectId=' + part(projectId), 'POST', rows)
export const startExecution = (data: StartExecutionRequest) => request<Execution>('executions', 'POST', data)
export const getExecution = (id: string, projectId: string) =>
  request<Execution>('executions/' + part(id) + '?projectId=' + part(projectId))
export const stopExecution = (id: string, projectId: string) =>
  request('executions/' + part(id) + '/stop?projectId=' + part(projectId), 'POST')

export type DebugResponse = Pick<
  Run['steps'][number],
  'statusCode' | 'url' | 'elapsedMs' | 'passed' | 'responseBody' | 'error'
>
export const debugApi = (data: {
  authRole: string
  projectId: string
  environmentRevision: string
  apiId: string
  environmentId: string
  input: Record<string, unknown>
}) => request<DebugResponse>('apis/debug', 'POST', data)
