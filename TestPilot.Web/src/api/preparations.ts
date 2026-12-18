import { request, part } from './http'
import type { Preparation, Preparations } from '../types'
import type { SavePreparationRequest, SavePreparationsRequest } from '../types/requests'
const planPath = (id: string) => 'plans/' + part(id) + '/preparation'
export const getPreparation = (id: string) => request<Preparation>(planPath(id))
export const savePreparation = (id: string, data: SavePreparationRequest) =>
  request<Preparation>(planPath(id), 'PUT', data)
export const getPreparations = () => request<Preparations>('preparations')
export const savePreparations = (data: SavePreparationsRequest) =>
  request<Preparations>('preparations', 'PUT', data)
