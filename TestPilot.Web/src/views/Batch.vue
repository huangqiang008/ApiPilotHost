<script setup lang="ts">
import { getBatch, checkBatch, startExecution } from '../api/executions'
import { ref, computed, onMounted, shallowRef } from 'vue'
import { ElButton, ElTag, ElCheckbox, ElCard, ElSelect, ElOption } from 'element-plus'
import { useWorkbench } from '../stores/workbench'
import { groupBy, category } from '../utils/display'
import { useNotifications, confirmAction } from '../composables/useNotifications'
import type { Batch } from '../types'
const { toast } = useNotifications()
const wb = useWorkbench(),
  version = wb.planTab?.epoch
const batch = shallowRef<Batch>(),
  selected = ref(new Set<string>()),
  task = ref(''),
  busy = ref(false)
const mode = ref('normal')
const picks = ref<Record<string, string[]>>({})
function issues(i: Batch['items'][number]) {
  if (!i.dataRows.length) return i.errors
  const chosen = picks.value[i.planId] ?? []
  if (!chosen.length) return ['请至少选择一个启用组']
  return i.dataRows.filter((r) => chosen.includes(r.id)).flatMap((r) => r.errors)
}
function setPick(i: Batch['items'][number], id: string, on: boolean) {
  const previous = picks.value[i.planId] ?? []
  picks.value[i.planId] = on ? [...previous, id] : previous.filter((v) => v !== id)
  if (issues(i).length) selected.value.delete(i.planId)
}
const groups = computed(() =>
  groupBy(batch.value?.items ?? [], category).map(([name, items]) => {
    const ready = items.filter((i) => !issues(i).length)
    return { name, items, ready, count: ready.filter((i) => selected.value.has(i.planId)).length }
  }),
)
// 确认和提交都按页面分组顺序，避免随勾选顺序改变执行流程。
const ready = computed(() => groups.value.flatMap((g) => g.ready))
function toggle(group: (typeof groups.value)[number], checked: boolean) {
  for (const i of group.ready)
    if (checked) selected.value.add(i.planId)
    else selected.value.delete(i.planId)
}
onMounted(async () => {
  const data = await getBatch(wb.workspace.projectId)
  if (version !== wb.planTab?.epoch) return
  if (data.projectId !== wb.workspace.projectId) throw Error('当前项目已切换，请刷新后重试')
  picks.value = Object.fromEntries(data.items.map((i) => [i.planId, i.dataRows.map((r) => r.id)]))
  batch.value = data
  const ids = new Set(wb.batchIds)
  selected.value = new Set(ready.value.filter((i) => ids.has(i.planId)).map((i) => i.planId))
  const skipped = ids.size - selected.value.size
  if (skipped) toast(skipped + ' 条所选计划未就绪，未勾选，请查看对应原因。')
})
async function start() {
  const data = batch.value
  if (!data || busy.value || version !== wb.planTab?.epoch || data.projectId !== wb.workspace.projectId)
    return
  const items = ready.value.filter((i) => selected.value.has(i.planId))
  if (!items.length || items.length > 100) throw Error('每批请选择1–100条计划')
  const selections = Object.fromEntries(
    items.filter((i) => i.dataRows.length).map((i) => [i.planId, [...picks.value[i.planId]!]]),
  )
  const payload = {
    kind: 'batch' as const,
    projectId: data.projectId,
    revision: data.revision,
    planIds: items.map((i) => i.planId),
    mode: mode.value,
    selections,
  }
  busy.value = true
  try {
    const check = await checkBatch(payload)
    const groupCount = check.items.reduce((n, i) => n + i.dataRows.length, 0)
    const steps = check.items.reduce((n, i) => n + i.steps, 0)
    const target = check.coverageTarget ? '采集代码覆盖率 · ' + check.coverageTarget : '普通执行'
    const names = check.items
      .map((i) => i.name + ' · ' + i.environment + ' ' + i.dataRows.map((r) => r.name).join('、'))
      .join('\n')
    if (
      !(await confirmAction(
        `确认按顺序执行以下 ${items.length} 条计划？共 ${groupCount} 组 · ${steps} 步。\n${target}\n${names}\n轮询可能追加请求。可能创建、修改或删除测试数据。一条失败后继续下一条。`,
        '确认执行',
      ))
    )
      return
    if (version !== wb.planTab?.epoch || data.projectId !== wb.workspace.projectId) return
    const value = await startExecution({ ...payload, revision: check.revision })
    if (wb.workspace.projectId === data.projectId) wb.monitorId = task.value = value.id
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <template v-if="task">
    <h1>批次已启动</h1>
    <p class="desc">右下方可查看逐条进度和报告。收起后可在设置的“最近执行任务”中重新打开。</p>
    <el-button id="show-batch-progress" @click="wb.monitorId = task">查看批次进度</el-button>
  </template>
  <template v-else-if="batch">
    <h1>批量执行计划</h1>
    <p class="desc">
      使用各计划已保存的输入和环境，按下方顺序逐条执行。一条失败后继续下一条。停止后不再启动后续计划。关闭页面不会停止后台任务。
    </p>
    <p v-if="batch.diagnostic" class="fail">采集不可用 · {{ batch.diagnostic }}</p>
    <div class="batch-toolbar">
      <el-select style="width: 230px" v-model="mode" aria-label="执行模式" :disabled="busy">
        <el-option value="normal" label="普通执行" />
        <el-option
          v-if="batch.coverageTarget"
          value="coverage"
          :label="'采集代码覆盖率 · ' + batch.coverageTarget"
        />
      </el-select>
      <el-button
        id="batch-select-ready"
        :disabled="busy"
        @click="selected = new Set(ready.map((i) => i.planId))"
      >
        全选已就绪
      </el-button>
      <el-button id="batch-clear" :disabled="busy" @click="selected.clear()">清空选择</el-button>
      <el-button id="batch-recheck" :disabled="busy" @click="wb.batch()">重新检查</el-button>
      <span id="batch-count" role="status">已选 {{ selected.size }} 条 · 每批最多 100 条</span>
      <el-button
        id="start-batch"
        type="primary"
        :loading="busy"
        :disabled="!selected.size || selected.size > 100"
        @click="start"
      >
        执行所选计划
      </el-button>
    </div>
    <el-card shadow="never" v-for="g in groups" :key="g.name" class="card batch-category">
      <h2>
        <el-checkbox
          class="batch-category-select"
          data-batch-category
          :disabled="busy || !g.ready.length"
          :indeterminate="g.count > 0 && g.count < g.ready.length"
          :model-value="!!g.count && g.count === g.ready.length"
          @change="toggle(g, !!$event)"
        >
          {{ g.name }}
          <el-tag>{{ g.items.length }} 条</el-tag>
        </el-checkbox>
      </h2>
      <div v-for="i in g.items" :key="i.planId" class="batch-plan">
        <el-checkbox
          :model-value="selected.has(i.planId)"
          @change="$event ? selected.add(i.planId) : selected.delete(i.planId)"
          :data-batch-plan="i.planId"
          :aria-label="'选择' + i.name"
          :disabled="busy || !!issues(i).length"
        />
        <div>
          <el-button link type="primary" :data-open-plan="i.planId" @click="wb.openPlan(i.planId)">
            {{ i.name }}
          </el-button>
          <p class="muted">
            {{
              i.dataRows.length ? (i.steps / i.dataRows.length) * (picks[i.planId]?.length ?? 0) : i.steps
            }}
            步 · {{ i.environment }}
          </p>
          <div v-if="i.dataRows.length">
            <el-checkbox
              v-for="r in i.dataRows"
              :key="r.id"
              :disabled="busy"
              :model-value="picks[i.planId]?.includes(r.id)"
              @change="setPick(i, r.id, !!$event)"
            >
              {{ r.name }}
            </el-checkbox>
            <small>已选 {{ picks[i.planId]?.length }} / {{ i.dataRows.length }} 组</small>
          </div>
          <p v-if="issues(i).length" class="fail">未就绪：{{ issues(i).join('；') }}</p>
          <p v-else class="pass">已就绪</p>
        </div>
      </div>
    </el-card>
    <p v-if="!groups.length" class="muted">当前项目没有计划。</p>
  </template>
  <p v-else>正在检查执行条件…</p>
</template>
