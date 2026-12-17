<script setup lang="ts">
import { ref, shallowRef, computed, onMounted, onUnmounted, watch } from 'vue'
import { ElButton, ElInput, ElTag, ElStatistic } from 'element-plus'
import { useWorkbench } from '../stores/workbench'
import { request, showError } from '../api/http'
import type { Overview, OverviewItem } from '../types'
import { groupBy, dateText, statusText } from '../utils/display'
const wb = useWorkbench(),
  projectId = wb.workspace.projectId
const filter = wb.overviewFilter
const result = shallowRef<Overview>(),
  selected = ref<string[]>([])
const statuses = ['passed', 'failed', 'running', 'cancelled', 'interrupted', 'not_run']
const label = (key: string) => (key === 'interrupted' ? '已中断' : statusText(key))
const ready = (i: OverviewItem) => !i.errors.length && i.status !== 'running'
// 每个分组先计算完整统计，再筛选可见行。筛选不会改变统计分母。
const groups = computed(() =>
  groupBy(result.value?.items ?? [], (i) => i.category).map(([name, items]) => ({
    name,
    total: items.length,
    passed: items.filter((i) => i.status === 'passed').length,
    failed: items.filter((i) => i.status === 'failed').length,
    pending: items.filter((i) => i.status === 'not_run').length,
    rows: items.filter(
      (i) =>
        (filter.status === 'all' || i.status === filter.status) &&
        (!filter.category || name === filter.category) &&
        (i.name + ' ' + name).toLowerCase().includes(filter.keyword.toLowerCase()),
    ),
  })),
)
const visible = computed(() => groups.value.filter((g) => g.rows.length))
function select(failed = false) {
  selected.value = visible.value.flatMap((g) =>
    g.rows.filter((i) => ready(i) && (!failed || i.status === 'failed')).map((i) => i.planId),
  )
}
watch(filter, () => (selected.value = []))
let timer: ReturnType<typeof setTimeout>,
  sequence = 0
function schedule() {
  clearTimeout(timer)
  if (result.value?.counts.running && !selected.value.length)
    timer = setTimeout(() => refresh().catch(showError), 2000)
}
watch(selected, schedule, { deep: true })
async function refresh(manual = false) {
  const id = ++sequence
  clearTimeout(timer)
  if (manual) selected.value = []
  const data = await request<Overview>('results/overview')
  if (sequence !== id || selected.value.length) return
  if (data.projectId !== projectId) throw Error('当前项目已切换，请刷新查看')
  result.value = data
  schedule()
}
onMounted(() => refresh())
onUnmounted(() => {
  sequence++
  clearTimeout(timer)
})
</script>
<template>
  <h1>当前自测结果</h1>
  <template v-if="result">
    <p class="subline">{{ wb.project?.name }} · 每条计划只统计最新一次执行，历史记录仍可查看</p>
    <div class="metric-grid result-metrics">
      <div class="card">
        <el-statistic :value="result.total" />
        <p>测试计划</p>
      </div>
      <button
        class="card"
        v-for="key in statuses"
        :key="key"
        :data-result-filter="key"
        :aria-pressed="filter.status === key"
        @click="filter.status = key"
      >
        <el-statistic :value="result.counts[key] || 0" />
        <p>{{ label(key) }}</p>
      </button>
    </div>
    <p class="muted">
      结果不按计划修改时间或被测版本失效。未就绪描述当前执行条件。取消或中断后仍会显示本次结果。
    </p>
    <div class="result-toolbar">
      <label>
        结果
        <select id="result-status" v-model="filter.status">
          <option value="all">全部</option>
          <option v-for="key in statuses" :key="key" :value="key">{{ label(key) }}</option>
        </select>
      </label>
      <label>
        分类
        <select id="result-category" v-model="filter.category">
          <option value="">全部分类</option>
          <option v-for="g in groups" :key="g.name">{{ g.name }}</option>
        </select>
      </label>
      <label>
        搜索
        <el-input id="result-keyword" v-model="filter.keyword" clearable placeholder="计划或分类名称" />
      </label>
      <el-button id="refresh-results" @click="refresh(true)">刷新结果</el-button>
    </div>
    <div class="result-toolbar">
      <el-button id="select-result-visible" @click="select()">选择当前列表中可执行的计划</el-button>
      <el-button id="clear-result-selection" @click="selected = []">清空选择</el-button>
      <el-button id="retry-result-failures" @click="select(true)">选择当前范围内失败项</el-button>
      <span id="result-selection-count" role="status">已选 {{ selected.length }} 条</span>
      <el-button
        id="execute-result-selection"
        type="primary"
        :disabled="!selected.length || selected.length > 50"
        @click="wb.batch(selected)"
      >
        执行所选计划…
      </el-button>
    </div>
    <p class="muted">执行前会进入批量页面重新检查条件并确认。每批最多50条。</p>
    <section v-for="g in visible" :key="g.name" class="card result-category">
      <h2>
        {{ g.name }}
        <el-tag>
          分类共 {{ g.total }} 条 · 通过 {{ g.passed }} · 失败 {{ g.failed }} · 未执行 {{ g.pending }}
        </el-tag>
      </h2>
      <div class="result-table-scroll">
        <table>
          <thead>
            <tr>
              <th>选择</th>
              <th>计划</th>
              <th>最新结果</th>
              <th>时间 / 环境</th>
              <th>详情</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="i in g.rows" :key="i.planId" :data-result-plan="i.planId">
              <td>
                <input
                  type="checkbox"
                  :data-result-select="i.planId"
                  :aria-label="'选择' + i.name"
                  v-model="selected"
                  :value="i.planId"
                  :disabled="!ready(i)"
                />
              </td>
              <td>
                {{ i.name }}
                <details v-if="i.errors.length">
                  <summary class="fail">当前未就绪</summary>
                  <ul>
                    <li v-for="e in i.errors" :key="e">{{ e }}</li>
                  </ul>
                </details>
              </td>
              <td>
                <el-tag :type="i.status === 'passed' ? 'success' : i.status === 'failed' ? 'danger' : 'info'">
                  {{ label(i.status) }}
                </el-tag>
              </td>
              <td>
                {{ i.startedAt ? dateText(i.startedAt) : '—' }}
                <br />
                <small>
                  {{ i.environmentName || i.environmentId || (i.startedAt ? '历史环境未记录' : '') }}
                </small>
              </td>
              <td>
                <el-button link :data-open-plan="i.planId" @click="wb.openPlan(i.planId)">计划</el-button>
                <el-button
                  link
                  type="primary"
                  v-if="i.reportAvailable && i.runId"
                  :data-open-run="i.runId"
                  @click="wb.openRun(i.runId)"
                >
                  最新报告
                </el-button>
                <span v-else class="muted">
                  {{ i.status === 'running' ? '执行中' : i.startedAt ? '无保留报告' : '' }}
                </span>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </section>
    <p v-if="!visible.length" class="empty">没有符合条件的计划。</p>
  </template>
  <p v-else class="muted">正在汇总每条计划的最近执行结果…</p>
</template>
