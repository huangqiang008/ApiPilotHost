<script setup lang="ts">
import { computed, ref, shallowRef, onMounted, watch } from 'vue'
import { ElSelect, ElOption, ElInput, ElButton, ElEmpty, ElTag } from 'element-plus'
import { request } from '../api/http'
import { useWorkbench } from '../stores/workbench'
import { dateText, statusText } from '../utils/display'
type Entry = {
  id: string
  startedAt: string
  status: string
  name?: string
  planId?: string
  planName?: string
  scope?: { partial: boolean }
  environmentName?: string
}
type Summary = {
  id: string
  total: number
  passed: number
  failed: number
  avgMs?: number
  sourceRevision?: string
  dataBaseline?: string
}
type Change = {
  plan: string
  group: string
  step: string
  kind: string
  path: string
  before: string
  after: string
}
type Diff = { before: Summary; after: Summary; warnings: string[]; changes: Change[]; truncated: boolean }
const props = defineProps<{ runId?: string }>()
const projectId = useWorkbench().workspace.projectId
const entries = shallowRef<Entry[]>([]),
  target = ref(''),
  baseline = ref(''),
  ignore = ref(''),
  diff = shallowRef<Diff>(),
  error = ref(''),
  busy = ref(false),
  filter = ref('')
const choices = computed(() =>
  entries.value.filter(
    (e) => e.id !== target.value && e.planId === entries.value.find((x) => x.id === target.value)?.planId,
  ),
)
const label = (e: Entry) =>
  dateText(e.startedAt) +
  ' · ' +
  (e.name ?? e.planName) +
  ' · ' +
  (e.environmentName ?? '') +
  ' ' +
  (e.scope?.partial ? '局部 ' : '') +
  statusText(e.status) +
  ' · ' +
  e.id.slice(-6)
let version = 0
watch([target, baseline, ignore], () => {
  diff.value = undefined
  error.value = ''
  version++
  busy.value = false
})
onMounted(async () => {
  try {
    const data = await request<{ runs: Entry[]; batches: Entry[] }>('regression/query', 'POST', {
      projectId,
      action: 'history',
    })
    entries.value = props.runId ? data.runs : data.batches
    target.value = props.runId ?? entries.value[0]?.id ?? ''
    baseline.value = choices.value[0]?.id ?? ''
  } catch (e) {
    error.value = (e as Error).message
  }
})
async function compare() {
  const id = ++version
  busy.value = true
  filter.value = ''
  error.value = ''
  try {
    const result = await request<Diff>('regression/query', 'POST', {
      projectId,
      action: 'compare',
      target: target.value,
      baseline: baseline.value,
      ignore: ignore.value
        .split(/[,，]/)
        .map((s) => s.trim())
        .filter(Boolean),
    })
    if (id === version) diff.value = result
  } catch (e) {
    if (id === version) error.value = (e as Error).message
  } finally {
    if (id === version) busy.value = false
  }
}
</script>
<template>
  <p>
    {{ runId ? '比较同一计划的两次执行' : '比较两个批次' }}，按计划、组和步骤 ID
    对齐。数组按下标比较，单步耗时增加至少 100 ms 且达到原来的 1.5 倍时提示。
  </p>
  <div class="pair">
    <div>
      基线
      <el-select aria-label="基线记录" v-model="baseline">
        <el-option v-for="e in choices" :key="e.id" :label="label(e)" :value="e.id" />
      </el-select>
    </div>
    <div>
      本次
      <el-select aria-label="目标记录" v-model="target" @change="baseline = choices[0]?.id ?? ''">
        <el-option v-for="e in entries" :key="e.id" :label="label(e)" :value="e.id" />
      </el-select>
    </div>
  </div>
  <p>
    <el-input
      v-model="ignore"
      placeholder="忽略动态字段，用逗号分隔，如 timestamp, $.data.traceId"
      clearable
    />
  </p>
  <el-button
    id="compare-reports"
    type="primary"
    :loading="busy"
    :disabled="!baseline || !target"
    @click="compare"
  >
    比较结果
  </el-button>
  <span v-if="!baseline">　缺少可比较的历史记录</span>
  <p v-if="error" class="fail">{{ error }}</p>
  <template v-if="diff">
    <div class="pair">
      <div v-for="s in [diff.before, diff.after]" :key="s.id" class="card">
        <strong>{{ s === diff.before ? '基线' : '本次' }} · {{ s.total }} 条计划</strong>
        <p>通过 {{ s.passed }}　失败 {{ s.failed }}　已发送步骤平均 {{ s.avgMs ?? '—' }} ms</p>
        <small>{{ s.sourceRevision ?? '未记录构建' }}　{{ s.dataBaseline }}</small>
      </div>
    </div>
    <p v-for="w in diff.warnings" :key="w" class="muted">{{ w }}</p>
    <p v-if="diff.truncated" class="fail">仅展示前 500 项，请缩小范围后复核。</p>
    <el-empty v-if="!diff.changes.length" description="可比较范围内未发现差异" />
    <el-select v-else v-model="filter" clearable placeholder="全部差异">
      <el-option v-for="k in new Set(diff.changes.map((c) => c.kind))" :key="k" :value="k" :label="k" />
    </el-select>
    <div class="change" v-for="(c, i) in diff.changes.filter((c) => !filter || c.kind === filter)" :key="i">
      <el-tag :type="c.kind.includes('修复') ? 'success' : c.kind.includes('失败') ? 'danger' : 'info'">
        {{ c.kind }}
      </el-tag>
      　{{ [c.plan, c.group, c.step, c.path].filter(Boolean).join(' / ') }}
      <div class="pair">
        <code>{{ c.before }}</code>
        <code>{{ c.after }}</code>
      </div>
    </div>
  </template>
</template>
<style scoped>
.pair {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(290px, 100%), 1fr));
  gap: 12px;
  margin: 10px 0;
}
.change {
  padding: 12px 0;
  border-bottom: 1px solid var(--el-border-color-light);
}
code {
  padding: 6px 10px;
  background: var(--el-fill-color-light);
  white-space: pre-wrap;
}
</style>
