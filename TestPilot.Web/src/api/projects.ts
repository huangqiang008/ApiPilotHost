import type { Workspace, Project } from '../types'
import type { SaveProjectRequest } from '../types/requests'
import { request, part } from './http'
export const getWorkspace = () => request<Workspace>('workspace')
export const listProjects = () => request<Project[]>('projects')
export const activateProject = (id: string) => request('projects/' + part(id) + '/activate', 'PUT')
export const addProject = (data: SaveProjectRequest) => request('projects', 'POST', data)
export const updateProject = (id: string, data: SaveProjectRequest) =>
  request('projects/' + part(id), 'PUT', data)
