import type { SaveEnvironmentRequest } from '../types/requests'
import { request, part } from './http'
export const checkSigning = (script: string, namesOnly = false) =>
  request<Record<string, string>>('environments/check-signing', 'POST', { script, namesOnly })
export const testLogin = (
  id: string,
  projectId: string,
  revision: string,
  role: string,
  data: SaveEnvironmentRequest,
) =>
  request<{ passed: boolean; message: string }>(
    'environments/' + part(id) + '/test-login?' + new URLSearchParams({ projectId, revision, role }),
    'POST',
    data,
  )
export const saveEnvironment = (
  id: string,
  projectId: string,
  revision: string,
  data: SaveEnvironmentRequest,
) =>
  request(
    'environments/' + part(id) + '?projectId=' + part(projectId) + '&revision=' + part(revision),
    'PUT',
    data,
  )
