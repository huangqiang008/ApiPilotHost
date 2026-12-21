import type { Environment } from '../types'

export const exampleScript = `const data = [request.method, request.path, request.query, timestamp, nonce].join('\\n')
return {
  'X-Timestamp': timestamp,
  'X-Nonce': nonce,
  'X-Signature': hmacSha256(secret, data)
}`
export const cloudScript = `return {
  timeStampData: timestamp,
  apiKeyData: md5(secret + timestamp).slice(8, 24)
}`

export function signingDraft(saved: Environment['signing']) {
  return {
    enabled: !!saved,
    pathPrefix: saved?.pathPrefix ?? '/',
    excludedSuffix: saved?.excludedSuffix ?? '',
    script: saved?.script ?? exampleScript,
    secret: '',
    clearSecret: false,
    hasSecret: !!saved?.hasSecret,
    headerNames: saved?.headerNames ?? [],
  }
}
export type SigningDraft = ReturnType<typeof signingDraft>

export function matchesSigning(rule: Pick<SigningDraft, 'pathPrefix' | 'excludedSuffix'>, path: string) {
  const normalize = (p: string) =>
    new URL('https://example.invalid/' + p.trim().replace(/^\/+/, '')).pathname
      .toLowerCase()
      .replace(/\/+$/, '')
  const current = normalize(path)
  const prefix = normalize(rule.pathPrefix)
  if (rule.excludedSuffix.trim() && current.endsWith(normalize(rule.excludedSuffix) || '/')) return false
  return !prefix || current === prefix || current.startsWith(prefix + '/')
}
