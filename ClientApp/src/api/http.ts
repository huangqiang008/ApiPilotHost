import axios from 'axios'
import { ref } from 'vue'

export const message = ref('')
let timer: ReturnType<typeof setTimeout>
export function toast(text: string) {
  message.value = text
  clearTimeout(timer)
  timer = setTimeout(() => (message.value = ''), 7000)
}
export function showError(e: unknown) {
  toast(e instanceof Error ? e.message : String(e))
}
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
    url: '/api/apiverify/' + path,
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
