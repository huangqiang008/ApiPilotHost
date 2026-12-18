export interface Session {
  authenticated: boolean
  username: string | null
  setupRequired: boolean
  canSetup: boolean
}

export async function getSession(): Promise<Session> {
  const response = await fetch('/access/session', { cache: 'no-store' })
  if (!response.ok) throw Error('无法获取登录状态，请稍后重试。')
  return response.json()
}

export async function signIn(username: string, password: string, setup: boolean) {
  const response = await fetch(setup ? '/access/setup' : '/access/login', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ username, password }),
  })
  if (!response.ok) {
    const result = await response.json().catch(() => null)
    throw Error(result?.error || '登录失败，请重试。')
  }
}
export async function signOut() {
  const response = await fetch('/access/logout', { method: 'POST' })
  if (!response.ok && response.status !== 401) throw Error('退出登录失败')
}
