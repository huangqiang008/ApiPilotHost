import { request, part } from './http'
import type { Execution, Batch } from '../types'
import type { StartExecutionRequest } from '../types/requests'
export const getBatch = () => request<Batch>('executions/batch-preparation')
export const startExecution = (data: StartExecutionRequest) => request<Execution>('executions', 'POST', data)
export const getExecution = (id: string) => request<Execution>('executions/' + part(id))
export const stopExecution = (id: string) => request('executions/' + part(id) + '/stop', 'POST')
