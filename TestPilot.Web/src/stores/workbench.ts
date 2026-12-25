import { deleteItems } from '../api/cleanup'
import { getMcpConfig } from '../api/mcp'
import { getWorkspace, listProjects } from '../api/projects'
import { getRun } from '../api/results'
import { defineStore } from 'pinia'
import { computed, ref, shallowRef } from 'vue'
import { RequestError } from '../api/http'
import { toast, clearMessage, confirmAction } from '../composables/useNotifications'
import type { Workspace, Project, McpConfig, Panel, Kind, View, Run } from '../types'
import { router } from '../router'
import { runStatus } from '../utils/display'
import { runWindow, type DirectoryKind, type DirectoryFilter } from '../api/directory'

export const useWorkbench = defineStore('workbench', () => {
  // 工作区快照只整体替换，页面编辑时单独复制草稿，避免进度刷新覆盖输入。
  const workspace = shallowRef<Workspace>({
    projectId: '',
    environmentRevision: '',
    apis: [],
    environments: [],
    generations: [],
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
  const requiredRoles = ref<{ projectId: string; environmentId: string; roles: string[] }>()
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
    requiredRoles.value = undefined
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
  // 只在当前浏览器标签页记住选择。首次进入才使用服务器提供的默认项目。
  const selectionKey = 'testpilot.projectId'
  async function load(target = workspace.value.projectId, allowFallback = false) {
    if (loading.value && !allowFallback) return false
    const id = ++loadId
    const [list, config] = await Promise.all([listProjects(), getMcpConfig()])
    if (id !== loadId) return false
    const requested = target || sessionStorage.getItem(selectionKey)
    const found = list.find((p) => p.id === requested)
    if (requested && !found && (!allowFallback || (target && target !== workspace.value.projectId)))
      throw Error('项目已不存在，请刷新工作台。')
    const selected = found ?? list.find((p) => p.active) ?? list[0]
    if (!selected) throw Error('未找到可用项目。')
    const ws = await getWorkspace(selected.id)
    if (id !== loadId) return false
    if (ws.projectId !== selected.id) throw Error('工作区项目与选择不一致，请刷新工作台。')
    if (ws.projectId !== workspace.value.projectId) {
      monitorId.value = ''
      resetTabs(true)
    }
    workspace.value = ws
    projects.value = list
    mcp.value = config
    sessionStorage.setItem(selectionKey, ws.projectId)
    if (requested && !found) toast('原项目已不存在，已打开“' + selected.name + '”。')
    return true
  }
  async function reload(target: string) {
    if (loading.value) return
    loading.value = true
    try {
      const previous = workspace.value.projectId
      if ((await load(target, true)) && previous === workspace.value.projectId) resetTabs(false)
    } finally {
      loading.value = false
    }
  }
  function refresh() {
    return reload(workspace.value.projectId)
  }
  function activate(id: string) {
    return reload(id)
  }
  function selectApi(id: string) {
    apiId.value = id
    show()
  }
  function selectRun(id: string) {
    return openRun(id, true)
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
  const generations = computed(() =>
    workspace.value.generations.filter((g) => (g.goal + g.summary).toLowerCase().includes(planQuery.value)),
  )
  const currentPlan = planId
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
  function directoryFilter(kind: DirectoryKind): DirectoryFilter {
    const projectId = workspace.value.projectId
    if (kind === 'apis') return { projectId, kind, search: apiQuery.value.trim() }
    if (kind === 'plans') return { projectId, kind, search: planQuery.value.trim() }
    const { status, time } = runFilter.value
    return {
      projectId,
      kind,
      search: runQuery.value,
      status: status === 'all' ? undefined : status,
      ...runWindow(time),
    }
  }
  const runMatches = ref<number>()
  const run = computed(() => {
    const selected = detail.value
    if (!selected) return
    const { search, status, from, until } = directoryFilter('runs')
    if (status && runStatus(selected) !== status) return
    if (
      from &&
      until &&
      (Date.parse(selected.startedAt) < Date.parse(from) ||
        Date.parse(selected.startedAt) >= Date.parse(until))
    )
      return
    const group = selected.planCategory?.trim() || '未分类'
    if (search && ![selected.planName, group].some((text) => text.toLowerCase().includes(search))) return
    return selected
  })
  async function openRun(id: string, fromDirectory = false) {
    // 侧栏和总览都按 ID 读取详情，过期请求不能切走当前页面。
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
    runId.value = id
    if (fromDirectory) show()
    else {
      filters.value.delete(projectId)
      await navigate('runs', 'detail')
    }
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
    requiredRoles,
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
    directoryFilter,
    generations,
    currentPlan,
    runFilter,
    run,
    runMatches,
    openRun,
    remove,
    deleting,
  }
})
