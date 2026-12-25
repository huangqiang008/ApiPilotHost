<script setup lang="ts">
import InputOrigins from '../components/InputOrigins.vue'
import type { Origin, Run } from '../types/results'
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
import { computed, nextTick, ref, watch } from 'vue'
import { useWorkbench } from '../stores/workbench'
import { json, dateText, environmentText, tone, runStatus, statusText } from '../utils/display'
import RoleBadge from '../components/RoleBadge.vue'
import RequestDetails from '../components/RequestDetails.vue'
const wb = useWorkbench()
const run = computed(() => wb.run)
const filter = ref('')
const onlyIssues = ref(false)
const targetStep = ref<Run['steps'][number]>()
const reveal = ref(0)
async function locateUpstream(origin: Origin) {
  const target = run.value?.steps.find(
    (step) => step.stepId === origin.sourceStep && step.dataRowId === origin.rowId,
  )
  if (!target) return
  onlyIssues.value = false
  await nextTick()
  targetStep.value = target
  reveal.value++
  await nextTick()
  const index = visibleSteps.value.indexOf(target)
  document.getElementById('report-step-' + index)?.scrollIntoView({ block: 'start' })
}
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
type StepResult = Run['steps'][number]
function groups(s: StepResult) {
  if (
    s.assertionGroups &&
    (s.checklist?.some((c) => c.groupName) || s.assertionGroups.some((g) => g.pending))
  )
    return s.assertionGroups
  return [{ name: '', indexes: s.assertions.map((_, i) => i), passed: 0, failed: 0, pending: 0 }]
}
function selectRow(s: StepResult) {
  filter.value = s.dataRowId || ''
  onlyIssues.value = false
}
function compare(s: StepResult) {
  if (!s.stepId || !s.dataRowId || !s.checklist) return []
  return run.value?.steps.filter((o) => o.stepId === s.stepId && o.dataRowId && o.checklist) ?? []
}
function columns(s: StepResult) {
  return [...new Set(compare(s).flatMap((o) => o.assertionGroups?.map((g) => g.name) ?? []))]
}
function fraction(s: StepResult, name: string) {
  const g = s.assertionGroups?.find((o) => o.name === name)
  return !g ? '不适用' : g.pending === g.indexes.length ? '未执行' : g.passed + '/' + g.indexes.length
}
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
      <details v-if="run.unexecuted?.length" class="card">
        <summary>未执行步骤 {{ run.unexecuted.length }}</summary>
        <template v-for="step in run.unexecuted" :key="JSON.stringify([step.rowId, step.stepId])">
          <p v-if="!filter || filter === step.rowId">
            {{ step.rowId }} · {{ step.stepId }} · {{ step.checklist.length }} 项未执行
            <span v-for="check in step.checklist" :key="check.index">
              · {{ check.groupName || '未分组' }} #{{ check.index + 1 }}
              {{ check.pointIds.join('、') }} {{ check.sourceIds.join('、') }}
            </span>
          </p>
        </template>
      </details>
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
          :id="'report-step-' + i"
          :reveal="targetStep === s ? reveal : 0"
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
          <RequestDetails v-if="s.request" :step="s" />
          <InputOrigins :origins="s.origins" link-steps @locate="locateUpstream" />
          <small v-if="!s.origins" class="muted">参数来源当次未记录</small>
          <details v-if="compare(s).length > 1">
            <summary>按步骤比较 · {{ s.name }}</summary>
            <div style="overflow-x: auto">
              <table class="comparison">
                <thead>
                  <tr>
                    <th>数据组</th>
                    <th v-for="n in columns(s)" :key="n">{{ n }}</th>
                    <th>步骤结果</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="o in compare(s)" :key="o.dataRowId">
                    <td>
                      <el-button
                        link
                        @click="selectRow(o)"
                      >
                        {{ o.dataRowName }}
                      </el-button>
                    </td>
                    <td v-for="n in columns(s)" :key="n">{{ fraction(o, n) }}</td>
                    <td :class="o.passed ? 'pass' : 'fail'">
                      {{ o.skipped ? '跳过' : o.passed ? '通过' : o.error || '失败' }}
                    </td>
                  </tr>
                </tbody>
              </table>
            </div>
          </details>
          <template v-for="(g, gi) in groups(s)" :key="gi">
            <h4 v-if="g.name">
              {{ g.name }} · 通过 {{ g.passed }} · 失败 {{ g.failed }} · 未执行 {{ g.pending }}
            </h4>
            <div v-for="j in g.indexes" :key="j">
              <small v-if="s.checklist?.[j]?.pointIds.length">
                测试点 {{ s.checklist[j].pointIds.join('、') }}
                <span v-if="s.checklist[j].sourceIds.length">
                  · 用例 {{ s.checklist[j].sourceIds.join('、') }}
                </span>
              </small>
              <p v-if="!s.assertions[j]" class="muted">第 {{ j + 1 }} 项未执行</p>
              <p v-for="a in [s.assertions[j]].filter(Boolean)" :key="j" :class="a.passed ? 'pass' : 'fail'">
                {{ a.passed ? '✓' : '×' }} {{ a.message || '响应检查' }} ·
                <span v-if="a.kind === 'responseSchema'">{{ a.error || '结构符合声明' }}</span>
                <template v-else>
                  <span v-if="a.kind">
                    {{ a.path || a.kind }} {{ a.operator }} · 预期 {{ json(a.expected) }} ·
                  </span>
                  {{ a.error || '实际值：' + json(a.actual) }}
                </template>
              </p>
            </div>
          </template>
          <template v-if="s.responseBody != null">
            <strong>响应正文</strong>
            <pre>{{ json(s.responseBody) }}</pre>
          </template>
          <p v-else-if="s.statusCode" class="muted">响应正文为空。</p>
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

<style scoped>
.comparison {
  width: 100%;
  margin-block: 8px;
  text-align: left;
  border-collapse: collapse;
}
.comparison :is(th, td) {
  padding: 8px;
  border-bottom: 1px solid var(--el-border-color-light);
}
summary {
  cursor: pointer;
}
</style>
