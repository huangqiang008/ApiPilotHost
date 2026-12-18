import type { Api, Plan, Run } from '../types'
export const json = (value: unknown) => JSON.stringify(value, null, 2)
export const clone = <T>(value: T): T => JSON.parse(JSON.stringify(value))
const statuses: Record<string, string> = {
  running: '执行中',
  passed: '通过',
  failed: '失败',
  cancelled: '已取消',
  interrupted: '服务重启中断',
  queued: '等待',
  completed: '已完成',
  not_run: '未执行',
}
export const statusText = (s: string) => statuses[s] || s
export const tone = (s: string) => (s === 'passed' ? 'pass' : s === 'failed' ? 'fail' : 'muted')
export const modeText = (s?: string) => (s === 'testCases' ? '已有用例自动化' : '开发自测')
export const dateText = (text: string) => new Date(text).toLocaleString()
export function groupBy<T>(items: T[], keyOf: (item: T) => string) {
  const groups = new Map<string, T[]>()
  for (const item of items) {
    const key = keyOf(item)
    if (!groups.has(key)) groups.set(key, [])
    groups.get(key)!.push(item)
  }
  return [...groups]
}
export function apiGroup(api: Api) {
  const group = api.group?.trim() || '未分组'
  // 兼容以目录命名的旧扫描结果，自定义路由继续使用原分组。
  if (/(^|[\\/])controllers$/i.test(group) || group === '根目录')
    return api.path.match(/^\/api\/(?:v\d+(?:\.\d+)?\/)?([^/{}]+)(?:\/|$)/i)?.[1] || group
  return group
}
export const category = (p: { category: string }) => p.category?.trim() || '未分类'
export const unsupported = (p: Plan) =>
  !!p.dataRows?.length ||
  p.steps.some((s) => s.kind === 'manual' || s.preScript || s.postScript) ||
  new Set(p.steps.map((s) => s.scenario || '')).size > 1
export const runStatus = (r: Run) =>
  !r.status || r.status === 'completed' ? (r.passed ? 'passed' : 'failed') : r.status
export const isFailed = (r: Run) => runStatus(r) === 'failed'
export const environmentText = (r: { environmentName?: string; environmentId?: string }) =>
  r.environmentName || r.environmentId || '历史环境未记录'
