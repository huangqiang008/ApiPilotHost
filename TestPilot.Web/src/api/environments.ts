import type { SaveEnvironmentRequest } from '../types/requests'
import { request, part } from './http'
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
