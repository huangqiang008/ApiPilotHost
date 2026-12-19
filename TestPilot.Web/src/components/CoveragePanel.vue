<script setup lang="ts">
import { computed, ref, shallowRef } from 'vue'
import Disclosure from './Disclosure.vue'
import { ElDialog, ElButton, ElCheckbox, ElOption, ElSelect, ElInput } from 'element-plus'
import { useWorkbench } from '../stores/workbench'
import { request, part } from '../api/http'
import { groupBy, dateText, statusText } from '../utils/display'
type Metric = { hit: number; total: number }
type Point = { id: string; path: number; hits: number }
type Line = {
  module: string
  class: string
  method: string
  file: string
  line: number
  hits: number
  branches: Point[]
  source?: string
  sourceError?: string
}
type Batch = {
  id: string
  startedAt: string
  full: boolean
  rowCounts: Record<string, number>
  items: { scope?: { environmentRevision: string }; status: string; name: string; runId?: string }[]
  coverage: {
    status: string
    diagnostic?: string
    detailState: string
    branches?: Metric
    methods?: Metric
    lines?: Metric
    calledApis: string[]
    passedApis: string[]
    totalApis: number
    ungroupedPlans: number
    excludedPlans: number
    unready: string[]
    build?: {
      fingerprint: string
      baseUrl: string
      tool: string
      rules: string
      sourceRevision: string
      dataBaseline: string
    }
  }
}
const props = defineProps<{ batchId: string }>()
const wb = useWorkbench(),
  project = wb.workspace.projectId
const batches = shallowRef<Batch[]>([]),
  lines = shallowRef<Line[]>([]),
  raw = ref(''),
  open = ref(false),
  gaps = ref(true),
  baseline = ref(''),
  previous = shallowRef<Line[]>([])
const current = computed(() => batches.value.find((b) => b.id === props.batchId))
const info = computed(() => current.value?.coverage)
const other = computed(() => batches.value.find((b) => b.id === baseline.value))
const options = computed(() =>
  batches.value.filter((b) => b.id !== props.batchId && b.coverage.detailState === 'ready'),
)
const comparable = computed(
  () =>
    !!info.value?.build &&
    info.value.build.fingerprint === other.value?.coverage.build?.fingerprint &&
    current.value?.items[0]?.scope?.environmentRevision === other.value?.items[0]?.scope?.environmentRevision,
)
const visible = computed(() =>
  groupBy(
    lines.value.filter((l) => !gaps.value || !l.hits || l.branches.some((b) => !b.hits)),
    (l) => l.module,
  ),
)
const prompt = computed(
  () =>
    `请为 TestPilot 项目 ${project} 拟定补测建议。先用 testpilot_execution 的 action=gaps（每页 50 条）读取缺口和相邻代码，再用 action=get、project_id=${project}、batch_id=${props.batchId} 分页读取命中与源码行，再用 testpilot_get_plan_context 核对本批计划、正式用例、需求及同构建源码。按方法和行号说明未命中的条件、数据前提、预期、依据、副作用和无法由公开 HTTP 触发的原因。列出新增或修改的数据组、必须拆分的流程、可能重复项和断言差异。保留人工预期，不得放宽断言。先用 testpilot_save_plans 传 supplement_batch_id=${props.batchId} 和 preview_only=true，展示清单。确认后保留相同内容，去掉 preview_only，传 preview_revision=previewRevision 保存，不自动执行。复跑须使用相同构建、环境和数据基线，比较新增、丢失和仍未命中位置。`,
)
const metric = (m?: Metric) =>
  !m?.total ? '不适用' : m.hit + '/' + m.total + ' · ' + ((100 * m.hit) / m.total).toFixed(1) + '%'
const detail = (id: string) =>
  request<{ lines: Line[]; raw: string }>(
    'results/batches/' + part(id) + '/coverage?projectId=' + part(project),
  )
async function show() {
  batches.value = await request<Batch[]>('results/batches?projectId=' + part(project))
  open.value = true
  if (info.value?.detailState === 'ready') {
    baseline.value = ''
    previous.value = []
    lines.value = []
    raw.value = ''
    try {
      const data = await detail(props.batchId)
      lines.value = data.lines
      raw.value = data.raw
    } catch (error) {
      batches.value = batches.value.map((b) =>
        b.id === props.batchId
          ? {
              ...b,
              coverage: {
                ...b.coverage,
                status: 'incomplete',
                diagnostic: '无法读取覆盖率附件，请核查附件状态。',
              },
            }
          : b,
      )
      throw error
    }
  }
}
async function compare() {
  previous.value = []
  const id = baseline.value
  if (id && comparable.value) {
    const data = await detail(id)
    if (id === baseline.value) previous.value = data.lines
  }
}
function points(rows: Line[]) {
  const result = new Map<string, { hit: boolean; name: string }>()
  for (const l of rows)
    for (const b of l.branches)
      result.set(b.id, {
        hit: !!b.hits || !!result.get(b.id)?.hit,
        name: `${l.module} · ${l.method} · ${l.file} #${l.line} · 路径 ${b.path}`,
      })
  return result
}
const delta = computed(() => {
  const before = points(previous.value),
    now = points(lines.value)
  return {
    新增命中: [...now].filter(([id, v]) => v.hit && !before.get(id)?.hit),
    本次未再命中: [...before].filter(([id, v]) => v.hit && !now.get(id)?.hit),
    仍未命中: [...now].filter(([id, v]) => !v.hit && !before.get(id)?.hit),
  }
})
function moduleMetric(module: string) {
  const values = [...points(lines.value.filter((l) => l.module === module)).values()]
  return { total: values.length, hit: values.filter((p) => p.hit).length }
}
function openReport(id: string) {
  open.value = false
  wb.openRun(id)
}
function download() {
  const link = document.createElement('a')
  link.href = URL.createObjectURL(new Blob([raw.value], { type: 'application/json' }))
  link.download = props.batchId + '.json'
  link.click()
  URL.revokeObjectURL(link.href)
}
</script>
<template>
  <el-button link type="primary" @click="show">批次报告 · 测试覆盖度</el-button>
  <el-dialog v-model="open" append-to-body width="85%" top="5vh" title="批次报告 · 测试覆盖度">
    <div v-if="current && info" class="coverage">
      <p>
        {{ current.id }} · {{ current.full ? '全量完成' : '部分批次' }} · 已选
        {{ current.items.length }} 条，排除 {{ info.excludedPlans }} 条 · 无分组计划
        {{ info.ungroupedPlans }} 条
      </p>
      <p>
        接口调用 {{ metric({ hit: info.calledApis.length, total: info.totalApis }) }} · 通过
        {{ info.passedApis.length }} 个接口 · 数据组通过
        {{
          metric({
            hit: current.rowCounts.passed ?? 0,
            total: Object.values(current.rowCounts).reduce((a, b) => a + b, 0),
          })
        }}
        <template v-for="(n, k) in current.rowCounts" :key="k">
          <span v-if="k !== 'passed'">· {{ statusText(String(k)) }} {{ n }}</span>
        </template>
      </p>
      <Disclosure>
        <template #title>计划结果与未就绪原因</template>
        <p v-for="i in current.items" :key="i.name">
          {{ i.name }} · {{ statusText(i.status) }}
          <el-button link v-if="i.runId" @click="openReport(i.runId)">查看结果</el-button>
        </p>
        <p v-for="e in info.unready" :key="e">{{ e }}</p>
      </Disclosure>
      <p v-if="info.status !== 'complete'">
        {{
          info.status === 'not_collected' ? '未采集' : info.status === 'collecting' ? '采集中' : '采集不完整'
        }}
        {{ info.diagnostic }}
      </p>
      <template v-else>
        <h3>
          分支 {{ metric(info.branches) }}　行 {{ metric(info.lines) }}　方法 {{ metric(info.methods) }}
        </h3>
        <p>整批实例统计包含启动、探活和后台活动。命中无法归属到某个组或某条计划。断言失败仍计入命中。</p>
        <Disclosure>
          <template #title>构建与过滤范围</template>
          <pre>{{ JSON.stringify(info.build, null, 2) }}</pre>
        </Disclosure>
        <p v-if="info.detailState !== 'ready'">明细已过期，保留采集摘要。</p>
        <template v-else>
          <Disclosure>
            <template #title>生成 AI 补测任务</template>
            <el-input type="textarea" :rows="5" readonly :model-value="prompt" />
          </Disclosure>
          <el-button link :disabled="!raw" @click="download">下载原始 JSON</el-button>
          <el-checkbox v-model="gaps">仅看未覆盖或部分覆盖</el-checkbox>
          <el-select
            v-model="baseline"
            clearable
            @change="compare"
            placeholder="选择比较基线"
            aria-label="比较批次"
          >
            <el-option
              v-for="b in options"
              :key="b.id"
              :value="b.id"
              :label="dateText(b.startedAt) + ' · ' + b.id"
            />
          </el-select>
          <div v-if="other">
            <p>基线分支 {{ metric(other.coverage.branches) }} · 本次 {{ metric(info.branches) }}</p>
            <div v-if="!comparable">
              构建、采集规则、环境或数据基线不同，暂停计算增量。
              <pre>{{ JSON.stringify([other.coverage.build, info.build], null, 2) }}</pre>
            </div>
            <template v-else-if="previous.length">
              <Disclosure v-for="(entries, k) in delta" :key="k">
                <template #title>{{ k }} · {{ entries.length }}</template>
                <p v-for="[id, v] in entries" :key="id">{{ v.name }}</p>
              </Disclosure>
            </template>
          </div>
          <Disclosure v-for="[module, rows] in visible" :key="module" open>
            <template #title>{{ module }} · 分支 {{ metric(moduleMetric(module)) }}</template>
            <Disclosure v-for="[cls, members] in groupBy(rows, (l) => l.class)" :key="cls">
              <template #title>{{ cls }}</template>
              <Disclosure v-for="[method, body] in groupBy(members, (l) => l.method)" :key="method">
                <template #title>{{ method }}</template>
                <div v-for="[file, source] in groupBy(body, (l) => l.file)" :key="file">
                  <strong>{{ file }}</strong>
                  <pre
                    v-for="l in source"
                    :key="l.line"
                    :class="{
                      miss: l.source != null && (!l.hits || l.branches.some((b) => !b.hits)),
                    }">{{l.line}}　{{l.hits}} 次　{{l.branches.length?'分支 '+l.branches.filter(b=>b.hits).length+'/'+l.branches.length:''}}　{{l.source??l.sourceError}} <small v-for="b in l.branches" :key="b.id"> 路径 {{b.path}} · {{b.hits}} 次</small></pre>
                </div>
              </Disclosure>
            </Disclosure>
          </Disclosure>
        </template>
      </template>
    </div>
    <p v-else>批次摘要未保留。</p>
  </el-dialog>
</template>
<style scoped>
.coverage {
  overflow-wrap: anywhere;
  max-height: 76vh;
  overflow: auto;
  padding: 0 12px 16px;
}
.coverage :deep(.el-collapse-item__header) {
  height: auto;
  min-height: 36px;
  line-height: 1.5;
  text-align: left;
}
.coverage :deep(.el-collapse-item__content) {
  padding-bottom: 8px;
}
.disclosure {
  padding: 8px 0 4px 14px;
}
pre {
  white-space: pre-wrap;
  padding: 5px;
  margin: 2px;
}
.miss {
  background: #fff0d8;
  color: #853700;
}
.el-select {
  margin: 12px;
  max-width: 90%;
}
</style>
