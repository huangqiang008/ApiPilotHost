<script setup lang="ts">
import CoveragePanel from './CoveragePanel.vue'
import { getExecution, stopExecution } from '../api/executions'
import { ElButton, ElTable, ElTableColumn } from 'element-plus'
import { onMounted, onUnmounted, shallowRef, computed } from 'vue'
import { useWorkbench } from '../stores/workbench'
import { statusText, tone } from '../utils/display'
import type { Execution } from '../types'
import { useNotifications } from '../composables/useNotifications'
const { showError } = useNotifications()
const props = defineProps<{ id: string }>(),
  wb = useWorkbench()
const projectId = wb.workspace.projectId
const task = shallowRef<Execution>()
const batch = computed(() => task.value?.suiteRun)
const count = (key: string) => batch.value?.items.filter((i) => i.status === key).length
let timer: ReturnType<typeof setTimeout>,
  disposed = false
// 关闭面板只中止本次监控，停止后台任务必须由用户显式触发。
async function poll() {
  const value = await getExecution(props.id, projectId)
  if (disposed || props.id !== wb.monitorId) return
  task.value = value
  if (value.status === 'running' || value.persistencePending)
    timer = setTimeout(() => poll().catch(showError), 600)
  else await wb.load()
}
async function report(id: string) {
  if ((await wb.openRun(id)) && wb.monitorId === props.id) wb.monitorId = ''
}
onMounted(poll)
onUnmounted(() => {
  disposed = true
  clearTimeout(timer)
})
</script>
<template>
  <section v-if="task" id="execution-progress" aria-live="polite">
    <div class="section-head">
      <h2>{{ task.name }} · {{ statusText(task.status) }}</h2>
      <el-button id="close-progress" @click="wb.monitorId = ''">收起</el-button>
    </div>
    <template v-if="batch">
      <p>
        {{ count('passed') }} 条通过 · {{ count('failed') }} 条失败 · {{ count('queued') }} 条等待 ·
        {{ count('cancelled') }} 条取消
      </p>
      <CoveragePanel v-if="task.status !== 'running' && !task.persistencePending" :batch-id="batch.id" />
      <el-table :data="batch.items" size="small">
        <el-table-column label="计划" prop="name" min-width="140" />
        <el-table-column label="结果" width="160">
          <template #default="{ row: item }">
            <span :class="tone(item.status)">{{ statusText(item.status) }}</span>
            <el-button
              link
              type="primary"
              v-if="item.runId"
              :data-execution-run="item.runId"
              @click="wb.openRun(item.runId)"
            >
              报告
            </el-button>
          </template>
        </el-table-column>
      </el-table>
    </template>
    <p v-if="task.run">
      {{ task.run.steps.length }} / {{ task.run.totalSteps }} 步 · {{ task.run.currentStepName }}
    </p>
    <p v-else>{{ batch ? '等待启动下一条计划…' : '准备执行…' }}</p>
    <p v-if="task.run?.dataRows?.length">
      {{ task.run.dataRows.filter((r) => r.status === 'passed').length }} /
      {{ task.run.dataRows.length }} 组通过
    </p>
    <p v-if="task.persistencePending" class="fail">报告暂未保存，正在重试写入。</p>
    <p v-if="task.error" class="fail">{{ task.error }}</p>
    <div class="actions">
      <el-button
        v-if="task.status === 'running'"
        id="stop-execution"
        type="danger"
        plain
        @click="stopExecution(props.id, projectId)"
      >
        停止执行
      </el-button>
      <el-button
        v-else-if="task.run && !batch && !task.persistencePending"
        id="open-execution-report"
        @click="report(task.run.id)"
      >
        查看报告
      </el-button>
    </div>
  </section>
</template>
