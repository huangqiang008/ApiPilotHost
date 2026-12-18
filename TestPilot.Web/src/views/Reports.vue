<script setup lang="ts">
import DetailHeader from '../components/DetailHeader.vue'
import { Download, List, Tickets } from '@element-plus/icons-vue'
import Disclosure from '../components/Disclosure.vue'
import { reportUrl } from '../api/results'
import { ElIcon, ElLink, ElTag, ElEmpty } from 'element-plus'
import { computed } from 'vue'
import { useWorkbench } from '../stores/workbench'
import { json, dateText, environmentText, tone, runStatus, statusText } from '../utils/display'
import RoleBadge from '../components/RoleBadge.vue'
const wb = useWorkbench()
const run = computed(() => wb.run)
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
          v-for="(s, i) in run.steps"
          :key="run.id + i"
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
            {{ a.error || '实际值：' + json(a.actual) }}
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
