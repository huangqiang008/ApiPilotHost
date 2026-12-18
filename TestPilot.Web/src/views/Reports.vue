<script setup lang="ts">
import Disclosure from '../components/Disclosure.vue'
import { getRun, reportUrl } from '../api/results'
import { ElButton, ElLink, ElTag, ElEmpty } from 'element-plus'
import { computed, shallowRef, watch } from 'vue'
import { useWorkbench } from '../stores/workbench'
import type { Run } from '../types'
import { useNotifications } from '../composables/useNotifications'
import { json, dateText, environmentText, tone, runStatus, statusText } from '../utils/display'
import RoleBadge from '../components/RoleBadge.vue'
const { showError } = useNotifications()
const wb = useWorkbench(),
  detail = shallowRef<Run>(),
  run = computed(() => (wb.run?.summaryOnly ? detail.value : wb.run))
watch(
  () => wb.run,
  async (selected, _, onCleanup) => {
    detail.value = undefined
    if (!selected?.summaryOnly) return
    let stale = false
    onCleanup(() => {
      stale = true
    })
    try {
      const data = await getRun(selected.id, wb.workspace.projectId)
      if (!stale) detail.value = data
    } catch (e) {
      if (!stale) showError(e)
    }
  },
  { immediate: true },
)
</script>
<template>
  <template v-if="run">
    <div class="section-head">
      <h1>{{ run.planName }}</h1>
      <span :class="tone(runStatus(run))">{{ statusText(runStatus(run)) }}</span>
      <el-link type="primary" class="report-link" :href="reportUrl(run.id)" download>导出HTML报告</el-link>
      <el-button
        id="delete-run"
        type="danger"
        plain
        :disabled="wb.deleting"
        @click="wb.remove('runs', [run.id])"
      >
        删除记录
      </el-button>
    </div>
    <p id="run-context" class="desc">
      分类：{{ wb.runCategory(run)
      }}{{
        run.planCategory == null
          ? wb.workspace.plans.some((p) => p.id === run?.planId)
            ? '（旧记录，按当前计划归类）'
            : '（旧记录，无法确认原分类）'
          : ''
      }}
      · 环境：{{ environmentText(run) }}
    </p>
    <p class="subline">
      {{ dateText(run.startedAt) }} · {{ run.elapsedMs }} ms ·
      {{ run.steps.filter((s) => s.passed).length }} 步通过 ·
      {{ run.steps.filter((s) => !s.passed && !s.skipped).length }} 步失败
    </p>
    <Disclosure v-for="(s, i) in run.steps" :key="run.id + i" class="card" open>
      <template #title>
        <b :class="s.passed ? 'pass' : 'fail'">{{ s.skipped ? '跳过' : s.passed ? '通过' : '失败' }}</b>
        {{ i + 1 }}. {{ s.name }}{{ s.dataRowName ? ' · ' + s.dataRowName : '' }}
        <el-tag disable-transitions type="info" size="small">
          HTTP {{ s.statusCode ?? '—' }} · {{ s.elapsedMs }} ms
        </el-tag>
        <RoleBadge :role="s.authRole" />
      </template>
      <p class="muted">{{ s.method }} {{ s.url }}</p>
      <p v-if="s.error" class="fail">{{ s.error }}</p>
      <p v-for="(a, j) in s.assertions" :key="j" :class="a.passed ? 'pass' : 'fail'">
        {{ a.passed ? '✓' : '×' }} {{ a.message || '响应检查' }} ·
        {{ a.error || '实际值：' + json(a.actual) }}
      </p>
      <pre>{{ json(s.responseBody) }}</pre>
    </Disclosure>
  </template>
  <template v-else>
    <h1>执行记录</h1>
    <el-empty :description="wb.workspace.runs.length ? '没有符合搜索或筛选条件的执行记录。' : '暂无报告。'" />
  </template>
</template>
