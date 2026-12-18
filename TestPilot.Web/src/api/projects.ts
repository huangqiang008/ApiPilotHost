import type { Workspace, Project } from '../types'
import type { SaveProjectRequest } from '../types/requests'
import { request, part } from './http'
export const getWorkspace = (projectId: string) =>
  request<Workspace>('workspace?compact=true&projectId=' + part(projectId))
export const listProjects = () => request<Project[]>('projects')
export const addProject = (data: SaveProjectRequest) => request<{ id: string }>('projects', 'POST', data)
export const updateProject = (id: string, data: SaveProjectRequest & { revision: string }) =>
  request('projects/' + part(id), 'PUT', data)
