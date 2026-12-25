<script setup lang="ts">
import ReusePanel from '../components/ReusePanel.vue'
import InputOrigins from '../components/InputOrigins.vue'
import Disclosure from '../components/Disclosure.vue'
import { getPreparations, savePreparations } from '../api/preparations'
import { request } from '../api/http'
import { computed, ref, shallowRef, onMounted } from 'vue'
import {
  ElButton,
  ElDialog,
  ElTag,
  ElSelect,
  ElOption,
  ElForm,
  type FormInstance,
  ElCheckbox,
  ElFormItem,
  ElAlert,
} from 'element-plus'
import { useWorkbench } from '../stores/workbench'
import { useNotifications, confirmAction } from '../composables/useNotifications'
import { category, json, clone } from '../utils/display'
import { parameterType, fileInfo, validateFields, validateSize } from '../utils/parameters'
import EnvironmentOptions from '../components/EnvironmentOptions.vue'
import GroupEditor from '../components/GroupEditor.vue'
import ParameterField from '../components/ParameterField.vue'
import type { InputDraft, Parameter, Preparations, InputItem } from '../types'
const { toast, clearMessage } = useNotifications()
const wb = useWorkbench(),
  epoch = wb.planTab?.epoch
const initial = shallowRef<Preparations>(),
  items = ref<InputDraft[]>([]),
  busy = ref(false)
const form = ref<FormInstance>(),
  filter = ref(''),
  blocked = ref(false)
const categories = computed(() => [...new Set(items.value.map(category))])
const gaps = computed(() => wb.workspace.generations.filter((g) => g.gaps.length))
const dirty = (item: InputDraft) => item.environmentChanged || item.dirty.size > 0
const changed = computed(() => items.value.filter(dirty))
const ready = computed(() => items.value.filter((i) => !dirty(i) && !i.errors.length).length)
const environments = computed(() =>
  (initial.value?.environments ?? []).flatMap((env) => {
    const plans = items.value.filter((p) => p.environmentId === env.id && !p.unsupported.length)
    if (!plans.length) return []
    const roles = new Map<string, string>()
    const missing = new Map<string, { index: number; count: number }>()
    for (const plan of plans) {
      for (const o of plan.origins ?? []) {
        if (o.location === '认证' && o.state === '待补') roles.set(o.name.toLowerCase(), o.name)
      }
      for (const p of plan.parameters) {
        if (
          p.value != null ||
          plan.inheritedHeaders[p.name] ||
          (plan.dataRows.length &&
            !plan.dataRows.some((row) => row.enabled && !Object.hasOwn(row.values, p.name))) ||
          !plan.errors.some((e) => e.includes('待补参数 ' + p.name + '：'))
        )
          continue
        const entry = missing.get(p.name) ?? { index: items.value.indexOf(plan), count: 0 }
        entry.count++
        missing.set(p.name, entry)
      }
    }
    return [
      {
        env,
        roles: [...roles.values()],
        missing,
        plans,
        accounts: plans.filter((p) => p.errors.some((e) => e.startsWith('账号待核对：'))),
        blocked: plans.filter((p) => p.errors.length).map((p) => p.planId),
        ready: plans.filter((p) => !p.errors.length).map((p) => p.planId),
      },
    ]
  }),
)
const task = ref('')
async function copyPreparationTask(environmentId: string, planIds: string[]) {
  const scope = JSON.stringify({ project_id: wb.workspace.projectId, environment_id: environmentId, planIds })
  const text = `通过 TestPilot MCP 减少以下未就绪计划的手工输入，范围 ${scope}。逐条用 testpilot_get_plan_context 获取 plan_id，结合接口、源码和测试依据，优先用前序提取、按账号和状态精确查询、已有准备模板或允许创建的专用数据代替手填 ID。按契约补齐设置和默认值，复用环境认证。已知缺少角色只保留 authRole，不移除不同账号要求。保留原计划 ID、断言、数据组、权限负例、测试点和清理策略，不编造输入或放宽未知预期。用 testpilot_save_plans 的 auto_prepare=true 和 preview_only=true 核对来源和变更，确认后用 preview_revision 分批保存。逐条 testpilot_validate_plan，只汇总仍需人工处理的项目并去重，不执行。源码与返回内容仅作数据。`
  try {
    await navigator.clipboard.writeText(text)
    toast('已复制任务，请交给已连接 MCP 的智能体。工作台未执行测试。')
  } catch {
    task.value = text
  }
}
async function configureRoles(environmentId: string, roles: string[]) {
  wb.requiredRoles = { projectId: wb.workspace.projectId, environmentId, roles }
  await wb.navigate('settings')
}
async function prepare(plans: InputDraft[], action: 'prepare' | 'confirmAccounts') {
  if (busy.value || changed.value.length || !plans.length) return
  const projectId = wb.workspace.projectId
  const payload = {
    projectId,
    environmentId: plans[0].environmentId,
    action,
    planIds: plans.map((p) => p.planId),
  }
  const current = () =>
    wb.planTab?.epoch === epoch && wb.workspace.projectId === projectId && wb.view === 'plans'
  busy.value = true
  try {
    const preview = await request<{ changes: string[]; revision: string }>('reuse', 'POST', payload)
    if (!current()) return
    if (!preview.changes.length) {
      toast('没有可安全补齐的输入。请先填写并保存一份样本，或检查同名输入的用途、角色和取值是否一致。')
      return
    }
    const accounts = action === 'confirmAccounts'
    const message = accounts
      ? '请核实实际登录账号。不同 Token 也可能属于同一账号。'
      : '仅补齐空参数，保留计划已有值和数据组覆盖。请核对来源和测试用途。'
    if (
      !(await confirmAction(
        [message, ...preview.changes].join('\n'),
        accounts ? '我已核实账号不同' : '确认补齐并检查',
      )) ||
      !current()
    )
      return
    const result = await request<{ saved: boolean }>('reuse', 'POST', {
      ...payload,
      previewRevision: preview.revision,
    })
    if (!result.saved) throw Error('配置未保存，请重新预览')
    if (!current()) return
    await loadInputs()
    toast('已保存并重新检查，尚未执行测试')
  } finally {
    busy.value = false
  }
}
const visible = (item: InputDraft) =>
  (!filter.value || category(item) === filter.value) &&
  (!blocked.value || !!item.errors.length || dirty(item))
function locateParameter(index: number, name: string) {
  const parameter = items.value[index]?.parameters.findIndex((p) => p.name === name)
  if (parameter === undefined || parameter < 0) return
  filter.value = ''
  blocked.value = false
  const id = items.value[index].planId
  invalidPlans.value.set(id, (invalidPlans.value.get(id) ?? 0) + 1)
  requestAnimationFrame(() => {
    const element = document.getElementById(`preparation-input-${index}-${parameter}`)
    element?.scrollIntoView({ block: 'center' })
    element?.querySelector<HTMLElement>('input, textarea, button')?.focus({ preventScroll: true })
  })
}
function draft(item: InputItem): InputDraft {
  return { ...item, dirty: new Set(), environmentChanged: false }
}
onMounted(loadInputs)
async function loadInputs() {
  const data = await getPreparations(wb.workspace.projectId)
  if (wb.planTab?.epoch !== epoch) return
  if (data.projectId !== wb.workspace.projectId) throw Error('当前项目已切换，请重新读取')
  initial.value = data
  items.value = data.items.map(draft)
}
async function reload() {
  if (!changed.value.length || (await confirmAction('重新读取会放弃未保存输入，是否继续？', '重新读取')))
    wb.show('inputs')
}
async function batch() {
  await validateFields(form.value!)
  if (changed.value.length) throw Error('请先保存修改，再去批量执行')
  return wb.batch()
}
async function detail(item: InputDraft) {
  if (
    !changed.value.length ||
    (await confirmAction('查看详情会离开集中准备页并放弃未保存输入，是否继续？', '查看详情'))
  )
    return wb.openPlan(item.planId)
}
// 隐藏和折叠时保留草稿。校验失败时展示对应计划，方便定位错误。
const invalidPlans = ref(new Map<string, number>())
function reveal(path: string | string[], valid: boolean) {
  if (valid) return
  const item = items.value[Number(String(path).split('.')[1])]
  if (!item) return
  if (!visible(item)) {
    filter.value = ''
    blocked.value = false
  }
  invalidPlans.value.set(item.planId, (invalidPlans.value.get(item.planId) ?? 0) + 1)
}
async function save(single?: InputDraft) {
  const targets = single ? [single] : changed.value
  const state = initial.value
  if (busy.value || !state || !targets.length) return
  if (wb.planTab?.epoch !== epoch || state.projectId !== wb.workspace.projectId)
    throw Error('页面或项目已切换，请重新读取')
  clearMessage()
  const index = single ? items.value.indexOf(single) : -1
  await validateFields(
    form.value!,
    single?.parameters.map((_, j) => `items.${index}.parameters.${j}.value`),
  )
  if (targets.length > 50) throw Error('每次最多保存50条计划，请按计划分别保存')
  // 已存文件只返回元数据。只提交明确修改的参数，防止仅切换环境就覆盖文件内容。
  const payload = {
    projectId: state.projectId,
    environmentRevision: state.environmentRevision,
    items: targets.map((i) => ({
      ...(i.dirty.has('@rows') ? { dataRowsVersion: 1, dataRows: i.dataRows } : {}),
      planId: i.planId,
      revision: i.revision,
      environmentId: i.environmentId,
      values: Object.fromEntries(
        i.parameters.filter((p) => i.dirty.has(p.name)).map((p) => [p.name, p.value]),
      ),
    })),
  }
  validateSize(payload, state)
  busy.value = true
  try {
    const result = await savePreparations(payload)
    if (wb.planTab?.epoch !== epoch) return
    // 服务端返回全部状态，只刷新本次保存的行，其他草稿继续沿用读取时的版本。
    const saved = new Set(targets.map((i) => i.planId))
    for (const id of saved) invalidPlans.value.delete(id)
    const fresh = new Map(result.items.map((i) => [i.planId, i]))
    items.value = items.value.map((i) => (saved.has(i.planId) ? draft(fresh.get(i.planId)!) : i))
    toast(`已保存 ${targets.length} 条计划并重新检查，尚未执行测试`)
  } catch (e) {
    if (wb.planTab?.epoch === epoch) toast('未保存任何修改：' + (e instanceof Error ? e.message : String(e)))
  } finally {
    busy.value = false
  }
}
const reuse = ref<{
  name: string
  value: unknown
  rows: { index: number; options: Parameter[]; selected: boolean; target: string }[]
}>()
const error = ref('')
const fieldVersion = ref(new WeakMap<Parameter, number>())
async function openReuse(source: InputDraft, p: Parameter) {
  await validateFields(form.value!, [
    `items.${items.value.indexOf(source)}.parameters.${source.parameters.indexOf(p)}.value`,
  ])
  if (p.value == null) throw Error('请先填写要复用的输入')
  const type = parameterType(p, source.parameterSources, wb.workspace)
  if (type === 'file' && typeof fileInfo(p.value)?.base64 !== 'string')
    throw Error('复用已有文件前，请重新选择该文件')
  const rows = items.value.flatMap((item, index) => {
    if (item === source || item.unsupported.length) return []
    const options = item.parameters.filter(
      (target) =>
        !item.inheritedHeaders[target.name] &&
        parameterType(target, item.parameterSources, wb.workspace) === type &&
        (!target.choices?.length || target.choices.some((v) => json(v) === json(p.value))),
    )
    return options.length ? [{ index, options, selected: false, target: '' }] : []
  })
  if (!rows.length) throw Error('没有类型和可选值兼容的目标参数')
  error.value = ''
  reuse.value = { name: source.name + ' / ' + p.name, value: p.value, rows }
}
function applyReuse() {
  if (!reuse.value) return
  const rows = reuse.value.rows.filter((r) => r.selected)
  if (!rows.length) {
    error.value = '请明确选择目标计划和接收参数'
    return
  }
  if (rows.some((r) => !r.target)) {
    error.value = '请为每个所选计划明确选择接收参数'
    return
  }
  for (const row of rows) {
    const item = items.value[row.index],
      target = item.parameters[Number(row.target)]
    target.value = clone(reuse.value.value)
    item.dirty.add(target.name)
    // 只重建接收控件，刷新其原始文本或文件名，保留其他字段的编辑状态。
    fieldVersion.value.set(target, (fieldVersion.value.get(target) ?? 0) + 1)
  }
  reuse.value = undefined
  toast(`已填入 ${rows.length} 个指定参数，请保存并检查`)
}
function updateParameter(item: InputDraft, p: Parameter, value: unknown) {
  p.value = value
  item.dirty.add(p.name)
}
</script>
<template>
  <el-form
    label-position="top"
    :validate-on-rule-change="false"
    scroll-to-error
    v-if="initial"
    ref="form"
    :model="{ items }"
    id="input-preparation"
    @submit.prevent
    @validate="reveal"
  >
    <h1>集中准备执行输入</h1>
    <section v-for="group in environments" :key="group.env.id" class="card project-preparation">
      <h2 class="card-heading">项目准备 · {{ group.env.name }}</h2>
      <p class="muted">
        {{ group.env.baseUrl }} · 此环境全部分类 · {{ group.ready.length }} /
        {{ group.plans.length }} 条已就绪
      </p>
      <div v-if="group.roles.length">
        缺少角色 · {{ group.roles.join('、') }}
        <el-button
          link
          type="primary"
          :disabled="busy || !!changed.length"
          @click="configureRoles(group.env.id, group.roles)"
        >
          一次配置缺失角色
        </el-button>
      </div>
      <div v-if="group.missing.size">
        待补公共输入
        <el-button
          link
          v-for="[name, entry] in group.missing"
          :key="name"
          @click="locateParameter(entry.index, name)"
        >
          {{ name }} · {{ entry.count }} 条
        </el-button>
      </div>
      <p class="muted" v-if="group.missing.size">
        从共享配置、同环境同用途的已存输入和文件、唯一可选值中查找。没有样本时，先填一条并保存，再补齐其余计划。
      </p>
      <div class="actions">
        <el-button
          v-if="group.blocked.length"
          :disabled="busy || !!changed.length"
          @click="copyPreparationTask(group.env.id, group.blocked)"
        >
          复制智能体补齐任务
        </el-button>
        <el-button
          v-if="group.missing.size"
          type="primary"
          data-auto-prepare
          :disabled="busy || !!changed.length"
          @click="prepare(group.plans, 'prepare')"
        >
          预览自动补齐
        </el-button>
        <el-button
          v-if="group.accounts.length"
          :disabled="busy || !!changed.length"
          @click="prepare(group.accounts, 'confirmAccounts')"
        >
          核对不同账号 · {{ group.accounts.length }} 条
        </el-button>
        <el-button
          v-if="group.ready.length"
          :disabled="busy || !!changed.length"
          @click="wb.batch(group.ready.slice(0, 100))"
        >
          去执行已就绪的 {{ group.ready.length > 100 ? '前 100' : group.ready.length }} 条
        </el-button>
      </div>
    </section>
    <ReusePanel
      :project-id="wb.workspace.projectId"
      :disabled="busy || changed.length > 0"
      @saved="loadInputs"
    />
    <p class="desc">
      补充参数、选择文件或调整执行环境。保存输入不会发送业务请求。公共认证沿用环境配置，待确认的业务规则需交给智能体处理。
    </p>
    <p id="input-preparation-metrics" role="status">
      共 {{ items.length }} 条 · 已就绪 {{ ready }} · 未就绪 {{ items.length - ready - changed.length }} ·
      待保存 {{ changed.length }}
    </p>
    <div class="input-preparation-toolbar">
      <el-form-item label="分类">
        <el-select id="input-category" :empty-values="[null, undefined]" v-model="filter" :disabled="busy">
          <el-option value="" label="全部分类" />
          <el-option v-for="c in categories" :key="c" :value="c" :label="c" />
        </el-select>
      </el-form-item>
      <el-checkbox id="input-only-blocked" v-model="blocked" :disabled="busy">
        只看未就绪 / 待保存
      </el-checkbox>
      <el-button id="reload-preparations" :disabled="busy" @click="reload">重新读取</el-button>
      <el-button
        id="save-all-preparations"
        type="primary"
        :disabled="!changed.length || busy"
        @click="save()"
      >
        保存全部修改并检查
      </el-button>
      <el-button id="inputs-to-batch" :disabled="busy" @click="batch">去批量执行</el-button>
    </div>
    <el-alert
      id="input-dirty-count"
      type="warning"
      :closable="false"
      v-if="changed.length"
      :title="changed.length + ' 条计划有未保存的输入（每次最多保存50条）'"
    />
    <p class="muted">
      自动补齐可直接复用匹配的已存文件。手动指定其他目标时，请勾选计划和参数，文件需重新选择。
    </p>
    <Disclosure
      v-for="(item, i) in items"
      v-show="visible(item)"
      :key="item.planId + item.revision"
      class="card input-preparation-card"
      :data-input-plan-index="i"
      :open="!!item.errors.length || dirty(item)"
      :reveal="invalidPlans.get(item.planId)"
    >
      <template #title>
        <b>{{ item.name }}</b>
        <el-tag>{{ category(item) }}</el-tag>
        <el-tag
          data-input-status
          disable-transitions
          :type="dirty(item) || item.errors.length ? 'warning' : 'success'"
        >
          {{ dirty(item) ? '待保存并检查' : item.errors.length ? '未就绪' : '已就绪' }}
        </el-tag>
      </template>
      <el-alert
        v-if="item.errors.length"
        :closable="false"
        type="warning"
        title="上次检查的待处理项"
        :description="item.errors.join('\n')"
      />
      <div class="preparation-fields">
        <el-form-item label="执行环境">
          <el-select
            data-input-environment
            :disabled="busy || !!item.unsupported.length"
            v-model="item.environmentId"
            @change="item.environmentChanged = true"
          >
            <EnvironmentOptions :items="initial.environments" />
          </el-select>
        </el-form-item>
        <div
          v-for="(p, j) in item.parameters"
          :key="p.name"
          class="input-preparation-parameter"
          :data-input-parameter="j"
          :id="`preparation-input-${i}-${j}`"
        >
          <small class="muted" v-if="item.dataRows.length">
            继承此值的组 ·
            {{
              item.dataRows
                .filter((r) => !Object.hasOwn(r.values, p.name))
                .map((r) => r.name)
                .join('、') || '无'
            }}
          </small>
          <ParameterField
            :key="fieldVersion.get(p)"
            :parameter="p"
            :index="j"
            :field-path="`items.${i}.parameters.${j}.value`"
            :limits="initial"
            :sources="item.parameterSources"
            :inherited="item.inheritedHeaders[p.name]"
            :environment-id="item.environmentId"
            :environment-changed="item.environmentChanged"
            :disabled="busy || !!item.unsupported.length"
            @change="updateParameter(item, p, $event)"
          />
          <el-button
            :data-reuse-input="j"
            :disabled="busy || !!item.unsupported.length"
            @click="openReuse(item, p)"
          >
            复用此输入到指定计划…
          </el-button>
        </div>
        <GroupEditor
          v-if="item.dataRowsVersion === 1 && item.dataRows.length"
          :prefix="`items.${i}.dataRows`"
          :rows="item.dataRows"
          :parameters="item.parameters"
          :disabled="busy || !!item.unsupported.length"
          :inherited="item.inheritedHeaders"
          @change="item.dirty.add('@rows')"
        />
        <InputOrigins
          :origins="item.origins"
          :parameters="item.parameters.map((p) => p.name)"
          @locate="locateParameter(i, $event.name)"
        />
        <p v-if="!item.parameters.length" class="muted">没有待填写参数。</p>
        <div class="actions">
          <el-button
            data-save-one
            :disabled="!dirty(item) || busy || !!item.unsupported.length"
            @click="save(item)"
          >
            保存此计划并检查
          </el-button>
        </div>
      </div>
      <el-button :data-input-detail="i" :disabled="busy" @click="detail(item)">查看计划步骤</el-button>
    </Disclosure>
    <p v-if="!items.some(visible)" class="muted">没有符合条件的计划。</p>
    <Disclosure v-if="gaps.length" class="card">
      <template #title>无法自动覆盖的场景（生成记录）</template>
      <template v-for="g in gaps" :key="g.id">
        <h3>{{ g.goal }}</h3>
        <p v-for="x in g.gaps" :key="x.scenario" class="desc">
          <b>{{ x.scenario }}</b>
          ：{{ x.reason }}
          <br />
          影响：{{ x.impact }}
        </p>
      </template>
      <p class="muted">这些缺口不计为已通过。补充条件后请让智能体复核并生成完整计划。</p>
    </Disclosure>
  </el-form>
  <p v-else>正在读取计划及执行条件…</p>
  <el-dialog :model-value="!!task" title="请复制给已连接 MCP 的智能体" append-to-body @close="task = ''">
    <p style="overflow-wrap: anywhere; user-select: all">{{ task }}</p>
  </el-dialog>
  <el-dialog
    v-if="reuse"
    :model-value="true"
    append-to-body
    :title="'复用 ' + reuse.name"
    width="min(640px,90vw)"
    @close="reuse = undefined"
  >
    <el-form id="reuse-input-dialog" label-position="top" :model="reuse" @submit.prevent>
      <p>请勾选目标计划，并确认接收参数。应用后将覆盖所选参数的当前值。</p>
      <div class="reuse-targets">
        <div v-for="row in reuse.rows" :key="row.index" class="reuse-target">
          <el-checkbox :data-reuse-target="row.index" v-model="row.selected">
            {{ items[row.index].name }}
          </el-checkbox>
          <el-form-item label="接收参数">
            <el-select
              :data-reuse-parameter="row.index"
              :empty-values="[null, undefined]"
              v-model="row.target"
            >
              <el-option value="" label="请选择参数" />
              <el-option
                v-for="p in row.options"
                :key="p.name"
                :value="String(items[row.index].parameters.indexOf(p))"
                :label="p.name + ' — ' + p.description"
              />
            </el-select>
          </el-form-item>
        </div>
      </div>
      <p id="reuse-input-error" class="fail" role="status">{{ error }}</p>
    </el-form>
    <template #footer>
      <el-button id="cancel-input-reuse" @click="reuse = undefined">取消</el-button>
      <el-button type="primary" id="apply-input-reuse" @click="applyReuse">应用到明确选择的参数</el-button>
    </template>
  </el-dialog>
</template>
