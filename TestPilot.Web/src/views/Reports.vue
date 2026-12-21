<script setup lang="ts">
import RegressionPanel from '../components/RegressionPanel.vue'
import DetailHeader from '../components/DetailHeader.vue'
import { Download, List, Tickets } from '@element-plus/icons-vue'
import Disclosure from '../components/Disclosure.vue'
import { reportUrl } from '../api/results'
import { ElIcon, ElLink, ElTag, ElEmpty } from 'element-plus'
import CoveragePanel from '../components/CoveragePanel.vue'
import { confirmAction } from '../composables/useNotifications'
import { validateRows, startExecution } from '../api/executions'
import { getPreparation } from '../api/preparations'
import { ElButton, ElCheckbox } from 'element-plus'
import { computed, ref, watch } from 'vue'
import { useWorkbench } from '../stores/workbench'
import { json, dateText, environmentText, tone, runStatus, statusText } from '../utils/display'
import RoleBadge from '../components/RoleBadge.vue'
const wb = useWorkbench()
const run = computed(() => wb.run)
const filter = ref('')
const onlyIssues = ref(false)
watch(
  () => run.value?.id,
  () => {
    filter.value = ''
    onlyIssues.value = false
  },
)
const visibleSteps = computed(
  () =>
    run.value?.steps.filter(
      (s) => (!filter.value || s.dataRowId === filter.value) && (!onlyIssues.value || !s.passed),
    ) ?? [],
)
async function retry() {
  const report = run.value
  if (!report) return
  const id = report.planId,
    projectId = wb.workspace.projectId
  const ids = report.dataRows.filter((r) => r.status === 'failed').map((r) => r.id)
  const prep = await getPreparation(id, projectId)
  const check = await validateRows(projectId, id, ids)
  if (check.errors.length) throw Error(check.errors.join('；'))
  if (
    check.scope.planRevision !== prep.revision ||
    check.scope.environmentRevision !== prep.environmentRevision
  )
    throw Error('计划已变化，请重新检查')
  const env = prep.environments.find((e) => e.id === prep.plan.environmentId)
  if (
    !env ||
    !(await confirmAction(
      `普通执行 · ${env.name} · ${env.baseUrl}。按当前计划重跑 ${ids.length} 个失败组，共 ${check.totalSteps} 步。轮询可能追加请求，可能创建、修改或删除测试数据。`,
      '确认执行',
    ))
  )
    return
  if (projectId !== wb.workspace.projectId || report.id !== run.value?.id) return
  const task = await startExecution({
    kind: 'plan',
    targetId: id,
    projectId,
    revision: check.revision,
    dataRowIds: ids,
  })
  if (projectId === wb.workspace.projectId) wb.monitorId = task.id
}
const category = computed(() => {
  const value = run.value?.planCategory
  return value == null ? '历史未分类' : value.trim() || '未分类'
})
const summary = computed(() => {
  const steps = run.value?.steps ?? []
  const skipped = steps.filter((step) => step.skipped).length
  const passed = steps.filter((step) => !step.skipped && step.passed).length
  return { passed, skipped, failed: steps.length - passed - skipped }
})
</script>
<template>
  <template v-if="run">
    <DetailHeader
      :title="run.planName"
      delete-id="delete-run"
      delete-label="删除当前记录"
      :disabled="wb.deleting"
      @remove="wb.remove('runs', [run.id])"
    >
      <template #status>
        <span class="run-status" :class="tone(runStatus(run))">{{ statusText(runStatus(run)) }}</span>
      </template>
      <template #actions>
        <el-link
          v-if="!run.summaryOnly"
          class="report-link"
          :underline="false"
          :icon="Download"
          :href="reportUrl(run.id, wb.workspace.projectId)"
          download
        >
          导出HTML报告
        </el-link>
      </template>
      <div id="run-context" class="detail-meta">
        <span :title="category">{{ category }}</span>
        <span :title="environmentText(run)">{{ environmentText(run) }}</span>
        <span>{{ dateText(run.startedAt) }}</span>
        <span>{{ run.elapsedMs }} ms</span>
      </div>
    </DetailHeader>
    <p class="muted" v-if="run.scope">
      计划版本 {{ run.scope.planRevision.slice(0, 12) }} · 环境版本
      {{ run.scope.environmentRevision.slice(0, 12) }} ·
      {{ run.scope.mode === 'coverage' ? '采集模式' : '未采集' }}
    </p>
    <RegressionPanel :key="run.id" :run-id="run.id" />
    <CoveragePanel v-if="run.scope?.batchId" :key="run.scope.batchId" :batch-id="run.scope.batchId" />
    <p v-if="run.status === 'interrupted'" class="fail">
      服务重启，执行中断。仅保留上次开始数据组时的摘要，请核查远端状态。
    </p>
    <p v-if="run.status === 'cancelled'" class="fail">已停止后续请求和清理，请核查残留数据。</p>
    <section v-if="run.dataRows?.length" class="card">
      <h2>
        {{ run.scope?.partial ? '仅执行' : '完整范围' }} {{ run.dataRows.length }}/{{
          run.scope?.enabledRows ?? run.dataRows.length
        }}
        组
      </h2>
      <el-button v-if="run.dataRows.some((r) => r.status === 'failed')" id="rerun-failed" @click="retry">
        仅重跑失败组
      </el-button>
      <el-checkbox v-model="onlyIssues">仅看失败或未执行</el-checkbox>
      <p class="report-groups">
        <el-button size="small" @click="filter = ''">全部步骤</el-button>
        <el-button
          v-for="row in run.dataRows.filter((r) => !onlyIssues || r.status !== 'passed')"
          :key="row.id"
          :type="filter === row.id ? 'primary' : 'default'"
          size="small"
          @click="filter = row.id"
        >
          {{ row.name }} · {{ statusText(row.status) }} · {{ row.elapsedMs }} ms
        </el-button>
      </p>
    </section>
    <p v-if="run.summaryOnly" class="muted">报告详情不可用，已保留执行摘要。</p>
    <template v-else>
      <section class="card run-summary">
        <h2 class="card-heading">
          <el-icon><Tickets /></el-icon>
          执行摘要
          <small class="muted">共 {{ run.steps.length }} 步</small>
        </h2>
        <div class="summary-counts">
          <span class="pass">{{ summary.passed }} 步通过</span>
          <span :class="summary.failed ? 'fail' : 'muted'">{{ summary.failed }} 步失败</span>
          <span class="muted">{{ summary.skipped }} 步跳过</span>
        </div>
        <div class="summary-track" aria-hidden="true">
          <span
            v-for="(step, i) in run.steps"
            :key="i"
            :class="step.skipped ? 'skipped' : step.passed ? 'passed' : 'failed'"
          />
        </div>
      </section>
      <section class="card step-list">
        <h2 class="card-heading">
          <el-icon><List /></el-icon>
          步骤结果
          <span class="directory-count">{{ run.steps.length }}</span>
        </h2>
        <Disclosure
          v-for="(s, i) in visibleSteps"
          :key="run.id + filter + i"
          class="run-step"
          :open="!s.passed && !s.skipped"
        >
          <template #title>
            <b :class="s.skipped ? 'muted' : s.passed ? 'pass' : 'fail'">
              {{ s.skipped ? '跳过' : s.passed ? '通过' : '失败' }}
            </b>
            {{ i + 1 }}. {{ s.name }}{{ s.dataRowName ? ' · ' + s.dataRowName : '' }}
            <el-tag disable-transitions type="info" size="small">
              HTTP {{ s.statusCode ?? '—' }} · {{ s.elapsedMs }} ms
            </el-tag>
            <RoleBadge :role="s.authRole" />
          </template>
          <p class="muted">{{ s.method }} {{ s.url }}</p>
          <p v-if="s.error" class="fail step-error">{{ s.error }}</p>
          <p v-for="(a, j) in s.assertions" :key="j" :class="a.passed ? 'pass' : 'fail'">
            {{ a.passed ? '✓' : '×' }} {{ a.message || '响应检查' }} ·
            <span v-if="a.kind === 'responseSchema'">{{ a.error || '结构符合声明' }}</span>
            <template v-else>
              <span v-if="a.kind">
                {{ a.path || a.kind }} {{ a.operator }} · 预期 {{ json(a.expected) }} ·
              </span>
              {{ a.error || '实际值：' + json(a.actual) }}
            </template>
          </p>
          <pre>{{ json(s.responseBody) }}</pre>
        </Disclosure>
      </section>
    </template>
  </template>
  <template v-else>
    <h1>执行记录</h1>
    <el-empty
      :description="
        !wb.project?.runCount
          ? '暂无报告。'
          : wb.runMatches === 0
            ? '没有符合搜索或筛选条件的执行记录。'
            : '展开分类，选择一条执行记录查看报告。'
      "
    />
  </template>
</template>
