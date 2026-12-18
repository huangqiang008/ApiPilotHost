import { deleteItems } from '../api/cleanup'
import { getMcpConfig } from '../api/mcp'
import { getWorkspace, listProjects, activateProject } from '../api/projects'
import { getRun } from '../api/results'
import { defineStore } from 'pinia'
import { computed, ref, shallowRef } from 'vue'
import { RequestError } from '../api/http'
import { toast, clearMessage, confirmAction } from '../composables/useNotifications'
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
  const view = computed(() => (router.currentRoute.value.name ?? 'overview') as View)
  let nextEpoch = 0
  function createTab(view: View, panel: Panel = 'detail') {
    return { view, search: '', panel, epoch: ++nextEpoch }
  }
  const tabs = ref([createTab('overview')])
  const tabFor = (name: View) => tabs.value.find((tab) => tab.view === name)
  const currentTab = computed(() => tabFor(view.value)!)
  const planTab = computed(() => tabFor('plans'))
  const search = computed({
    get: () => currentTab.value.search,
    set: (value: string) => (currentTab.value.search = value),
  })
  const panel = computed(() => currentTab.value.panel)
  const epoch = computed(() => currentTab.value.epoch)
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
  function resetSelection(name: View) {
    if (name === 'apis') apiId.value = ''
    if (name === 'plans') {
      planId.value = generationId.value = ''
      batchIds.value = []
    }
    if (name === 'runs') {
      runId.value = ''
      detail.value = undefined
    }
  }
  function resetTabs(projectChanged: boolean) {
    const retained = tabs.value.filter(
      (tab) => !projectChanged || tab.view === 'overview' || tab.view === view.value,
    )
    for (const tab of tabs.value) resetSelection(tab.view)
    tabs.value = retained.map((tab) => createTab(tab.view))
    reportId++
    clearMessage()
  }
  function show(next: Panel = 'detail') {
    currentTab.value.panel = next
    currentTab.value.epoch = ++nextEpoch
    reportId++
    clearMessage()
  }
  // 普通切换复用原页。只有打开指定计划、报告等明确跳转才替换目标面板。
  async function navigate(next: View, section?: Panel) {
    if (next === view.value && !section) return
    const existing = tabFor(next)
    if (!existing) tabs.value.push(createTab(next, section))
    else if (section) Object.assign(existing, createTab(next, section))
    reportId++
    clearMessage()
    if (next !== view.value) await router.replace({ name: next })
  }
  async function closeTab(name: View) {
    if (name === 'overview' || loading.value) return
    const index = tabs.value.findIndex((tab) => tab.view === name)
    if (index < 1) return
    if (name === view.value) await navigate(tabs.value[index - 1].view)
    if (name === view.value) return
    tabs.value = tabs.value.filter((tab) => tab.view !== name)
    resetSelection(name)
  }
  async function load() {
    const id = ++loadId
    const [ws, list, config] = await Promise.all([getWorkspace(), listProjects(), getMcpConfig()])
    if (id !== loadId) return false
    if (ws.projectId !== workspace.value.projectId) {
      monitorId.value = ''
      resetTabs(true)
    }
    workspace.value = ws
    projects.value = list
    mcp.value = config
    return true
  }
  async function refresh() {
    loading.value = true
    try {
      const projectId = workspace.value.projectId
      if ((await load()) && projectId === workspace.value.projectId) resetTabs(false)
    } finally {
      loading.value = false
    }
  }
  async function activate(id: string) {
    if (loading.value) return
    loading.value = true
    try {
      await activateProject(id)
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
      await navigate('plans', 'detail')
    }
  }
  async function batch(ids: string[] = []) {
    batchIds.value = ids
    await navigate('plans', 'batch')
  }
  const query = (name: Kind) => tabFor(name)?.search.toLowerCase() ?? ''
  const apiQuery = computed(() => query('apis'))
  const planQuery = computed(() => query('plans'))
  const runQuery = computed(() => query('runs').trim())
  const apis = computed(() =>
    workspace.value.apis.filter((a) =>
      (a.name + a.path + a.description + apiGroup(a)).toLowerCase().includes(apiQuery.value),
    ),
  )
  const plans = computed(() =>
    workspace.value.plans.filter((p) =>
      (p.name + category(p) + p.description).toLowerCase().includes(planQuery.value),
    ),
  )
  const generations = computed(() =>
    workspace.value.generations.filter((g) => (g.goal + g.summary).toLowerCase().includes(planQuery.value)),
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
          (r.planName + ' ' + runCategory(r)).toLowerCase().includes(runQuery.value) &&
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
      value = await getRun(id, projectId)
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
    await navigate('runs', 'detail')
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
    if (
      !(await confirmAction(
        '删除项目“' + project.value?.name + '”的' + scope + '？\n' + effects + '\n删除后无法恢复。',
        '确认删除',
      ))
    )
      return
    if (projectId !== workspace.value.projectId || deleting.value) return
    deleting.value = true
    clearMessage()
    const previous = epoch.value
    try {
      const result = await deleteItems({ projectId, kind, ids, generationIds, all })
      if (
        projectId !== workspace.value.projectId ||
        !(await load()) ||
        projectId !== workspace.value.projectId
      )
        return
      const tab = tabFor(kind)
      if (tab?.epoch === previous) {
        resetSelection(kind)
        if (tab.panel !== 'cleanup') tab.panel = 'detail'
        tab.epoch = ++nextEpoch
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
    tabs,
    currentTab,
    planTab,
    closeTab,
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
