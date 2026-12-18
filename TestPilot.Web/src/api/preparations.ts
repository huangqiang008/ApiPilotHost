import { request, part } from './http'
import type { Preparation, Preparations } from '../types'
import type { SavePreparationRequest, SavePreparationsRequest } from '../types/requests'
const planPath = (id: string) => 'plans/' + part(id) + '/preparation'
export const getPreparation = (id: string, projectId: string) =>
  request<Preparation>(planPath(id) + '?projectId=' + part(projectId))
export const savePreparation = (id: string, data: SavePreparationRequest) =>
  request<Preparation>(planPath(id), 'PUT', data)
export const getPreparations = (projectId: string) =>
  request<Preparations>('preparations?projectId=' + part(projectId))
export const savePreparations = (data: SavePreparationsRequest) =>
  request<Preparations>('preparations', 'PUT', data)
