<script setup lang="ts">
import RegressionPanel from '../components/RegressionPanel.vue'
import Disclosure from '../components/Disclosure.vue'
import { getOverview } from '../api/results'
import { ref, shallowRef, computed, onActivated, onDeactivated, watch } from 'vue'
import {
  ElButton,
  ElInput,
  ElTag,
  ElStatistic,
  ElIcon,
  ElSelect,
  ElOption,
  ElCheckbox,
  ElCheckboxGroup,
  ElTable,
  ElTableColumn,
  ElCard,
  ElFormItem,
  ElForm,
  ElEmpty,
} from 'element-plus'
import { Tickets, CircleCheck, CircleClose, Loading, Remove, Warning, Clock } from '@element-plus/icons-vue'
import { useWorkbench } from '../stores/workbench'
import { useNotifications } from '../composables/useNotifications'
import type { Overview, OverviewItem } from '../types'
import { groupBy, dateText, statusText } from '../utils/display'
const { showError } = useNotifications()
const wb = useWorkbench(),
  projectId = wb.workspace.projectId
const filter = wb.overviewFilter
const result = shallowRef<Overview>(),
  selected = ref<string[]>([])
const icons = [CircleCheck, CircleClose, Loading, Remove, Warning, Clock]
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
  if (wb.view === 'overview' && result.value?.counts.running && !selected.value.length)
    timer = setTimeout(() => refresh().catch(showError), 2000)
}
watch(selected, schedule, { deep: true })
async function refresh(manual = false) {
  const id = ++sequence
  clearTimeout(timer)
  if (manual) selected.value = []
  const data = await getOverview(projectId)
  if (sequence !== id) return
  if (data.projectId !== projectId) throw Error('当前项目已切换，请刷新查看')
  result.value = data
  // 切回时保留仍可执行的勾选项，避免已删除或正在执行的计划留在批量选择中。
  if (selected.value.length) {
    const available = new Set(visible.value.flatMap((g) => g.rows.filter(ready).map((i) => i.planId)))
    selected.value = selected.value.filter((id) => available.has(id))
  }
  schedule()
}
onActivated(() => refresh())
onDeactivated(() => {
  sequence++
  clearTimeout(timer)
})
</script>
<template>
  <h1>当前自测结果</h1>
  <RegressionPanel />
  <template v-if="result">
    <p class="subline">{{ wb.project?.name }} · 每条计划显示最近一次完整范围的执行结果，修改计划或环境后仍保留该结果</p>
    <div class="metric-grid result-metrics">
      <div class="card">
        <p>测试计划</p>
        <el-statistic :value="result.total" />
        <span class="metric-symbol">
          <el-icon><Tickets /></el-icon>
        </span>
      </div>
      <el-button
        class="card"
        v-for="(key, index) in statuses"
        :key="key"
        :data-result-filter="key"
        :aria-pressed="filter.status === key"
        @click="filter.status = key"
      >
        <p>{{ label(key) }}</p>
        <el-statistic :value="result.counts[key] || 0" />
        <span class="metric-symbol">
          <el-icon><component :is="icons[index]" /></el-icon>
        </span>
      </el-button>
    </div>
    <el-form class="result-controls" :model="filter" @submit.prevent>
      <div class="result-toolbar">
        <el-form-item label="结果">
          <el-select id="result-status" v-model="filter.status">
            <el-option value="all" label="全部" />
            <el-option v-for="key in statuses" :key="key" :value="key" :label="label(key)" />
          </el-select>
        </el-form-item>
        <el-form-item label="分类">
          <el-select id="result-category" :empty-values="[null, undefined]" v-model="filter.category">
            <el-option value="" label="全部分类" />
            <el-option v-for="g in groups" :key="g.name" :value="g.name" :label="g.name" />
          </el-select>
        </el-form-item>
        <el-form-item label="搜索">
          <el-input id="result-keyword" v-model="filter.keyword" clearable placeholder="计划或分类名称" />
        </el-form-item>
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
          :disabled="!selected.length || selected.length > 100"
          @click="wb.batch(selected)"
        >
          执行所选计划…
        </el-button>
      </div>
      <p class="muted">执行前会进入批量页面重新检查条件并确认。每批最多100条。</p>
    </el-form>
    <el-checkbox-group v-model="selected">
      <el-card shadow="never" v-for="g in visible" :key="g.name" class="result-category">
        <h2>
          {{ g.name }}
          <el-tag disable-transitions>
            分类共 {{ g.total }} 条 · 通过 {{ g.passed }} · 失败 {{ g.failed }} · 未执行 {{ g.pending }}
          </el-tag>
        </h2>
        <el-table :data="g.rows" row-key="planId">
          <el-table-column label="选择" width="58" align="center">
            <template #default="{ row: i }">
              <el-checkbox
                :data-result-select="i.planId"
                :aria-label="'选择' + i.name"
                :value="i.planId"
                :disabled="!ready(i as OverviewItem)"
              />
            </template>
          </el-table-column>
          <el-table-column label="计划" min-width="180">
            <template #default="{ row: i }">
              <span :data-result-plan="i.planId">
                {{ i.name }}
              </span>
              <Disclosure v-if="i.dataRows?.length">
                <template #title>数据组结果</template>
                <p v-for="r in i.dataRows" :key="r.id">
                  {{ r.name }} · {{ statusText(r.status) }} · {{ r.elapsedMs }} ms
                </p>
              </Disclosure>
              <Disclosure v-if="i.errors.length">
                <template #title><span class="fail">当前未就绪</span></template>
                <ul>
                  <li v-for="e in i.errors" :key="e">{{ e }}</li>
                </ul>
              </Disclosure>
            </template>
          </el-table-column>
          <el-table-column label="最新结果" min-width="112">
            <template #default="{ row: i }">
              <el-tag
                disable-transitions
                :type="i.status === 'passed' ? 'success' : i.status === 'failed' ? 'danger' : 'info'"
              >
                {{ label(i.status) }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column label="时间 / 环境" min-width="180">
            <template #default="{ row: i }">
              <small v-if="i.scope">
                版本 {{ i.scope.planRevision.slice(0, 8) }} {{ i.stale ? '· 配置已变化' : '' }}
                <span v-if="i.dataRows?.length">
                  · {{ i.dataRows.filter((r: { status: string }) => r.status === 'passed').length }}/{{
                    i.dataRows.length
                  }}
                  组通过
                </span>
              </small>
              <br v-if="i.scope" />
              {{ i.startedAt ? dateText(i.startedAt) : '—' }}
              <br />
              <small>
                {{ i.environmentName || i.environmentId || (i.startedAt ? '历史环境未记录' : '') }}
              </small>
            </template>
          </el-table-column>
          <el-table-column label="详情" min-width="140">
            <template #default="{ row: i }">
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
            </template>
          </el-table-column>
        </el-table>
      </el-card>
    </el-checkbox-group>
    <el-empty v-if="!result.total" class="card empty" :image-size="100">
      <template #description>
        <h2>还没有测试计划</h2>
        <p>先在设置中绑定源码，或准备生成任务交给智能体。</p>
      </template>
      <div>
        <el-button @click="wb.navigate('settings')">项目设置</el-button>
        <el-button type="primary" @click="wb.navigate('plans', 'generate')">准备生成计划</el-button>
      </div>
    </el-empty>
    <el-empty v-else-if="!visible.length" description="没有符合条件的计划。" />
  </template>
  <p v-else class="muted">正在汇总每条计划的最近执行结果…</p>
</template>
