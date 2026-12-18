import axios from 'axios'
export const apiBase = import.meta.env.VITE_API_BASE || '/api/testpilot'
export class RequestError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message)
  }
}
export async function request<T = void>(
  path: string,
  method: 'GET' | 'POST' | 'PUT' = 'GET',
  data?: unknown,
): Promise<T> {
  const result = await axios.request<T>({
    url: apiBase + '/' + path,
    method,
    data,
    validateStatus: () => true,
  })
  if (result.status === 401) {
    location.assign('/login.html')
    throw Error('登录已过期，请重新登录')
  }
  if (result.status >= 400) {
    const body = result.data as { error?: string; detail?: string; errors?: unknown } | null
    throw new RequestError(
      body?.error || body?.detail || (body?.errors ? JSON.stringify(body.errors) : 'HTTP ' + result.status),
      result.status,
    )
  }
  return result.data
}
export const part = encodeURIComponent
