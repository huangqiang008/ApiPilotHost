import { defineStore } from 'pinia'
import { computed, ref, shallowRef } from 'vue'
import { request, RequestError, toast, part, message } from '../api/http'
import type { Workspace, Project, McpConfig, Panel, Kind, View, Run } from '../types'
import { router } from '../router'
import { apiGroup, category, runStatus } from '../utils/display'

export const useWorkbench = defineStore('workbench', () => {
  // 工作区快照只整体替换，页面编辑时单独复制草稿，避免进度刷新覆盖输入。
  const workspace = shallowRef<Workspace>({
    projectId: '',
    environmentRevision: '',
    apis: [],
    plans: [],
    environments: [],
    generations: [],
    runs: [],
    schemas: {},
    executions: [],
  })
  const projects = ref<Project[]>([]),
    mcp = ref<McpConfig>({ enabled: false })
  const project = computed(() => projects.value.find((p) => p.id === workspace.value.projectId))
  const view = computed(() => router.currentRoute.value.name as View)
  const search = ref(''),
    panel = ref<Panel>('detail'),
    epoch = ref(0)
  const apiId = ref(''),
    planId = ref(''),
    generationId = ref(''),
    runId = ref('')
  const monitorId = ref(''),
    batchIds = ref<string[]>([])
  const detail = shallowRef<Run>(),
    loading = ref(false)
  let loadId = 0,
    reportId = 0
  function resetSelections() {
    detail.value = undefined
    planId.value = apiId.value = generationId.value = runId.value = ''
    batchIds.value = []
  }
  function show(next: Panel = 'detail') {
    panel.value = next
    epoch.value++
    reportId++
    message.value = ''
  }
  async function navigate(next: View, section: Panel = 'detail') {
    search.value = ''
    if (next === view.value) {
      show(section)
      return
    }
    // 路由提交时一起更换面板，防止在目标页面短暂挂载上一页的清理或编辑视图。
    const release = router.afterEach((to, _from, failure) => {
      if (to.name === next && !failure) show(section)
    })
    try {
      await router.replace({ name: next })
    } finally {
      release()
    }
  }
  async function load() {
    const id = ++loadId
    const [ws, list, config] = await Promise.all([
      request<Workspace>('workspace'),
      request<Project[]>('projects'),
      request<McpConfig>('mcp/config'),
    ])
    if (id !== loadId) return false
    if (ws.projectId !== workspace.value.projectId) {
      resetSelections()
      monitorId.value = search.value = ''
      show()
    }
    workspace.value = ws
    projects.value = list
    mcp.value = config
    return true
  }
  async function refresh() {
    loading.value = true
    try {
      if (await load()) {
        resetSelections()
        show()
      }
    } finally {
      loading.value = false
    }
  }
  async function activate(id: string) {
    if (loading.value) return
    loading.value = true
    try {
      await request('projects/' + part(id) + '/activate', 'PUT')
      await refresh()
    } finally {
      loading.value = false
    }
  }
  function selectApi(id: string) {
    apiId.value = id
    show()
  }
  function selectRun(id: string) {
    runId.value = id
    show()
  }
  function selectGeneration(id: string) {
    generationId.value = id
    show('generation')
  }
  function selectPlan(id: string) {
    planId.value = id
    generationId.value = ''
    show()
  }
  async function openPlan(id: string) {
    const version = epoch.value
    if ((await load()) && version === epoch.value) {
      planId.value = id
      generationId.value = ''
      await navigate('plans')
    }
  }
  async function batch(ids: string[] = []) {
    batchIds.value = ids
    await navigate('plans', 'batch')
  }
  const query = computed(() => search.value.toLowerCase())
  const apis = computed(() =>
    workspace.value.apis.filter((a) =>
      (a.name + a.path + a.description + apiGroup(a)).toLowerCase().includes(query.value),
    ),
  )
  const plans = computed(() =>
    workspace.value.plans.filter((p) =>
      (p.name + category(p) + p.description).toLowerCase().includes(query.value),
    ),
  )
  const generations = computed(() =>
    workspace.value.generations.filter((g) => (g.goal + g.summary).toLowerCase().includes(query.value)),
  )
  const api = computed(
    () => workspace.value.apis.find((a) => a.id === apiId.value) ?? workspace.value.apis[0],
  )
  const currentPlan = computed(() => planId.value || workspace.value.plans[0]?.id)
  const overviewFilters = ref(new Map<string, { status: string; category: string; keyword: string }>())
  const overviewFilter = computed(() => {
    const id = workspace.value.projectId
    if (!overviewFilters.value.has(id))
      overviewFilters.value.set(id, { status: 'all', category: '', keyword: '' })
    return overviewFilters.value.get(id)!
  })
  const filters = ref(new Map<string, { status: string; time: string }>())
  const runFilter = computed(() => {
    const id = workspace.value.projectId
    if (!filters.value.has(id)) filters.value.set(id, { status: 'all', time: 'all' })
    return filters.value.get(id)!
  })
  const categoryMap = computed(() => new Map(workspace.value.plans.map((p) => [p.id, category(p)])))
  // 空分类是执行时保存的值，只有缺失快照的历史报告才回退到当前计划。
  function runCategory(r: Run) {
    return r.planCategory == null
      ? (categoryMap.value.get(r.planId) ?? '历史未分类')
      : r.planCategory.trim() || '未分类'
  }
  const records = computed(() => {
    const r = detail.value
    return r && r.id === runId.value
      ? [r, ...workspace.value.runs.filter((item) => item.id !== r.id)]
      : workspace.value.runs
  })
  const runs = computed(() => {
    const { status, time } = runFilter.value
    const start = new Date(),
      end = new Date()
    start.setHours(0, 0, 0, 0)
    end.setHours(24, 0, 0, 0)
    if (time !== 'all') start.setDate(start.getDate() - Number(time) + 1)
    return records.value
      .filter(
        (r) =>
          (r.planName + ' ' + runCategory(r)).toLowerCase().includes(query.value.trim()) &&
          (status === 'all' || runStatus(r) === status) &&
          (time === 'all' || (Date.parse(r.startedAt) >= +start && Date.parse(r.startedAt) < +end)),
      )
      .sort((a, b) => Date.parse(b.startedAt) - Date.parse(a.startedAt))
  })
  const run = computed(() => runs.value.find((r) => r.id === runId.value) ?? runs.value[0])
  async function openRun(id: string) {
    // 工作区只带最近的报告。详情按 ID 单独读取，过期请求不能切走当前页面。
    const key = ++reportId,
      projectId = workspace.value.projectId
    let value: Run
    try {
      value = await request<Run>('runs/' + part(id) + '?projectId=' + part(projectId))
    } catch (e) {
      if (key !== reportId) return false
      if (e instanceof RequestError && e.status === 404) throw Error('当前项目未找到该报告，请刷新结果')
      throw e
    }
    if (key !== reportId || workspace.value.projectId !== projectId) return false
    if (value.id !== id) throw Error('报告编号不匹配，请刷新后重试')
    detail.value = value
    filters.value.delete(projectId)
    runId.value = id
    await navigate('runs')
    return true
  }
  const deleting = ref(false)
  async function remove(kind: Kind, ids: string[], generationIds: string[] = [], all = false) {
    if (deleting.value) return
    const projectId = workspace.value.projectId
    const scope =
      kind === 'apis'
        ? all
          ? '全部接口'
          : ids.length + ' 个接口'
        : kind === 'plans'
          ? all
            ? '全部计划及生成记录'
            : ids.length +
              ' 条计划' +
              (generationIds.length ? '及 ' + generationIds.length + ' 条生成记录' : '')
          : all
            ? '全部执行记录及结果摘要'
            : ids.length + ' 条执行记录'
    const effects =
      kind === 'apis'
        ? '已保存计划的接口快照和执行报告会保留。重新扫描项目会重新导入源码中仍存在的接口。'
        : kind === 'plans'
          ? '历史执行报告会保留。'
          : '相关报告和结果摘要会同步清理；若还有较早记录，总览会显示剩余记录的最近结果。'
    if (!confirm('删除项目“' + project.value?.name + '”的' + scope + '？\n' + effects + '\n删除后无法恢复。'))
      return
    deleting.value = true
    message.value = ''
    const previous = epoch.value
    try {
      const result = await request<{ deleted: number; deletedGenerations: number }>(
        'maintenance/delete',
        'POST',
        { projectId, kind, ids, generationIds, all },
      )
      if (
        projectId !== workspace.value.projectId ||
        !(await load()) ||
        projectId !== workspace.value.projectId
      )
        return
      if (epoch.value === previous) {
        resetSelections()
        show(panel.value === 'cleanup' ? 'cleanup' : 'detail')
      }
      toast(
        '已删除 ' +
          result.deleted +
          (kind === 'apis' ? ' 个接口' : kind === 'plans' ? ' 条计划' : ' 条执行记录') +
          (result.deletedGenerations ? '及 ' + result.deletedGenerations + ' 条生成记录' : ''),
      )
    } finally {
      deleting.value = false
    }
  }
  return {
    overviewFilter,
    workspace,
    projects,
    project,
    mcp,
    view,
    search,
    panel,
    epoch,
    apiId,
    planId,
    generationId,
    runId,
    monitorId,
    batchIds,
    loading,
    show,
    navigate,
    load,
    refresh,
    activate,
    selectApi,
    selectRun,
    selectGeneration,
    selectPlan,
    openPlan,
    batch,
    apis,
    plans,
    generations,
    api,
    currentPlan,
    runFilter,
    records,
    runs,
    run,
    runCategory,
    openRun,
    remove,
    deleting,
  }
})
