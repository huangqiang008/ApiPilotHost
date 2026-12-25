<script setup lang="ts">
import { Document, Box, Setting, List, VideoPlay, CircleCheck } from '@element-plus/icons-vue'
import DetailHeader from '../components/DetailHeader.vue'
import Disclosure from '../components/Disclosure.vue'
import GroupEditor from '../components/GroupEditor.vue'
import { startExecution } from '../api/executions'
import { getPreparation, savePreparation } from '../api/preparations'
import { computed, ref, shallowRef, onMounted, nextTick } from 'vue'
import {
  ElButton,
  ElIcon,
  ElSelect,
  ElTag,
  ElOption,
  ElForm,
  type FormInstance,
  ElTable,
  ElTableColumn,
  ElCard,
  ElFormItem,
  ElAlert,
} from 'element-plus'
import { useWorkbench } from '../stores/workbench'
import { useNotifications, confirmAction } from '../composables/useNotifications'
import { clone, json } from '../utils/display'
import { inputRows, validateFields, validateSize } from '../utils/parameters'
import type { Plan, Preparation, Parameter, Step } from '../types'
import RoleBadge from '../components/RoleBadge.vue'
import WorkflowTasks from '../components/WorkflowTasks.vue'
import PlanDesign from '../components/PlanDesign.vue'
import ParameterField from '../components/ParameterField.vue'
import EnvironmentOptions from '../components/EnvironmentOptions.vue'
const { clearMessage, toast } = useNotifications()
const { id } = defineProps<{ id: string }>()
const wb = useWorkbench(),
  epoch = wb.planTab?.epoch
const clearedBindings = ref(new Set<string>())
const baseline = shallowRef<Preparation>(),
  plan = ref<Plan>(),
  busy = ref(false),
  notice = ref(''),
  version = ref(0)
const form = ref<FormInstance>(),
  readiness = ref<HTMLElement>()
const info = ref<'description' | 'design'>()
function toggleInfo(panel: 'description' | 'design') {
  info.value = info.value === panel ? undefined : panel
  form.value?.$el.closest('main')?.scrollTo(0, 0)
}
const ready = computed(
  () => !notice.value && !baseline.value?.errors.length && !baseline.value?.unsupported.length,
)
const converting = ref(false)
const legacy = computed(
  () =>
    !!baseline.value?.plan.dataRows.length &&
    baseline.value.plan.dataRowsVersion == null &&
    baseline.value.unsupported.length === 1,
)
const locked = computed(() => (!!baseline.value?.unsupported.length && !converting.value) || busy.value)
function preview() {
  if (!plan.value) return
  converting.value = true
  for (const row of plan.value.dataRows) row.goal ||= row.name
  notice.value = '转换预览。请核对目标、依据、启用状态和输入。保存后更新原计划。'
}
const env = computed(() => baseline.value?.environments.find((e) => e.id === plan.value?.environmentId))
const steps = computed(() =>
  plan.value?.steps.map((step) => ({
    step,
    api: step.apiSnapshot ?? baseline.value?.referencedApis?.find((a) => a.id === step.apiId),
    rows: inputRows(step.input),
  })),
)
const parameterSources = computed(() =>
  steps.value?.map(({ step, api }) => ({
    apiId: step.apiId,
    body: step.input?.body,
    requestSchema: api?.requestSchema,
  })),
)
function roles(value?: string) {
  const choices = [
    { value: '', name: '默认认证（公共token或步骤原配置）' },
    { value: 'anonymous', name: '未登录（不发送认证）' },
    ...(env.value?.roleCredentials ?? []).map((r) => ({
      value: r.role,
      name: r.role + (r.hasToken ? '' : '（token待补）'),
    })),
  ]
  // 切换环境后保留无法匹配的角色，防止执行身份被静默改回默认。
  if (value) {
    const match = choices.find((o) => o.value.toLowerCase() === value.toLowerCase())
    if (match) match.value = value
    else choices.push({ value, name: value + '（当前环境未配置）' })
  }
  return choices
}
function accept(result: Preparation) {
  if (epoch !== wb.planTab?.epoch || id !== wb.currentPlan) return false
  if (result.projectId !== wb.workspace.projectId || result.plan.id !== id)
    throw Error('项目或计划已切换，请刷新后重试')
  clearedBindings.value.clear()
  baseline.value = result
  converting.value = false
  plan.value = clone(result.plan)
  notice.value = ''
  version.value++
  return true
}
onMounted(async () => {
  accept(await getPreparation(id, wb.workspace.projectId))
})
async function openPreparation() {
  if (
    json(plan.value) !== json(baseline.value?.plan) &&
    !(await confirmAction('离开将放弃未保存的修改，是否继续？', '去集中准备'))
  )
    return
  wb.show('inputs')
}
async function save(execute = false) {
  const before = baseline.value,
    draft = plan.value
  if (!before || !draft || locked.value || !form.value) return
  clearMessage()
  await validateFields(form.value)
  const { projectId, revision, environmentRevision } = before
  if (epoch !== wb.planTab?.epoch || projectId !== wb.workspace.projectId || id !== wb.currentPlan)
    throw Error('当前项目或计划已切换，请刷新后重试')
  // 仅提交更改的角色。空字符串也是显式修改，表示恢复公共认证。
  const previous = new Map(before.plan.steps.map((s) => [s.id, s.authRole || '']))
  const authRoles = Object.fromEntries(
    draft.steps.filter((s) => previous.get(s.id) !== (s.authRole || '')).map((s) => [s.id, s.authRole || '']),
  )
  if (
    converting.value &&
    (execute || !(await confirmAction('确认将预览中的数据组更新到原计划？保存不会发起请求。', '确认转换')))
  )
    return
  const payload = {
    ...(draft.dataRows.length || before.plan.dataRows.length
      ? { dataRows: draft.dataRows, dataRowsVersion: 1, confirmConversion: converting.value }
      : {}),
    projectId,
    revision,
    environmentRevision,
    environmentId: draft.environmentId,
    authRoles,
    inheritParameters: draft.parameters
      .filter(
        (p) => p.value === null && draft.profile?.parameters[p.name] && !clearedBindings.value.has(p.name),
      )
      .map((p) => p.name),
    values: Object.fromEntries(draft.parameters.map((p) => [p.name, p.value])),
  }
  validateSize(payload, before)
  busy.value = true
  try {
    const result = await savePreparation(id, payload)
    if (!accept(result) || wb.view !== 'plans') return
    if (!execute) {
      toast('执行输入已保存')
      return
    }
    // 保存、服务端预检和人工确认全部成功后才发起执行，避免页面切换后误启动。
    if (result.errors.length || result.unsupported.length) {
      await nextTick()
      readiness.value?.scrollIntoView({ block: 'center' })
      toast('尚未开始执行，请补齐上方列出的执行条件')
      return
    }
    if (!env.value) throw Error('请选择执行环境')
    if (
      !(await confirmAction(
        `向 ${env.value.baseUrl} 执行“${result.plan.name}”？\n计划 1 条 · ${result.plan.dataRows.filter((r) => r.enabled).length} 组 · ${(result.plan.dataRows.filter((r) => r.enabled).length || 1) * result.plan.steps.length} 步。轮询可能追加请求，可能创建、修改或删除测试数据。`,
        '确认执行',
      ))
    )
      return
    if (epoch !== wb.planTab?.epoch || projectId !== wb.workspace.projectId) return
    const execution = await startExecution({
      kind: 'plan',
      targetId: id,
      projectId,
      revision: result.executionRevision,
    })
    if (projectId === wb.workspace.projectId) wb.monitorId = execution.id
  } finally {
    busy.value = false
  }
}
function updateParameter(p: Parameter, value: unknown, inherit = false) {
  if (!inherit && value == null) clearedBindings.value.add(p.name)
  else clearedBindings.value.delete(p.name)
  p.value = value
  notice.value = '参数已修改，尚未保存。保存输入后重新检查。'
}
function updateRole(step: Step, value: string) {
  step.authRole = value
  notice.value = '执行角色已修改，尚未保存。保存输入后重新检查。'
}
</script>
<template>
  <el-form
    class="plan-editor"
    label-position="top"
    :validate-on-rule-change="false"
    scroll-to-error
    v-if="plan && baseline"
    :key="version"
    ref="form"
    :model="plan"
    @submit.prevent
  >
    <DetailHeader
      :title="plan.name"
      delete-id="delete-plan"
      delete-label="删除当前计划"
      :disabled="wb.deleting || busy"
      @remove="wb.remove('plans', [id])"
    >
      <template #actions>
        <el-button id="save-inputs" :disabled="locked" @click="save()">保存输入</el-button>
        <el-button
          id="execute-plan"
          :icon="VideoPlay"
          type="primary"
          :disabled="locked || converting"
          @click="save(true)"
        >
          {{ baseline.unsupported.length ? '需整理后执行' : '执行测试' }}
        </el-button>
      </template>
      <div class="detail-meta">
        <el-tag disable-transitions v-if="ready" id="readiness" type="success" size="small">
          <el-icon><CircleCheck /></el-icon>
          执行条件已就绪
        </el-tag>
        <el-tag disable-transitions v-else type="warning" size="small">
          {{ notice ? '待重新检查' : '执行前需处理' }}
        </el-tag>
        <span>{{ plan.steps.length }} 个步骤</span>
        <el-button
          link
          :icon="Document"
          :aria-expanded="info === 'description'"
          @click="toggleInfo('description')"
        >
          计划说明
        </el-button>
        <el-button
          v-if="plan.design"
          id="toggle-design"
          link
          :icon="Box"
          :aria-expanded="info === 'design'"
          @click="toggleInfo('design')"
        >
          测试场景与依据
        </el-button>
      </div>
    </DetailHeader>
    <section v-if="info === 'description'" class="card plan-description">
      <h2>计划说明</h2>
      <p class="desc">{{ plan.description || '此计划由智能体生成。' }}</p>
    </section>
    <PlanDesign v-if="info === 'design'" :plan="plan" />
    <div v-if="!ready" ref="readiness" id="readiness">
      <el-alert
        :closable="false"
        type="warning"
        show-icon
        :title="notice || '执行前需处理'"
        :description="notice ? '' : baseline.errors.join('\n')"
      />
      <el-alert
        v-if="baseline.unsupported.length"
        :closable="false"
        type="warning"
        title="当前计划需要整理后才能运行。原步骤和数据完整保留，不会跳过必要检查。"
      />
      <el-button v-if="!notice" :disabled="busy" @click="openPreparation">集中准备并自动补齐</el-button>
    </div>
    <el-card shadow="never" class="card">
      <h2 class="card-heading">
        <el-icon><Setting /></el-icon>
        执行准备
      </h2>
      <div class="preparation-grid">
        <el-form-item label="执行环境">
          <el-select
            id="plan-environment"
            v-model="plan.environmentId"
            :disabled="locked"
            @change="notice = '环境已切换，保存输入或执行时会按新环境重新检查。'"
          >
            <EnvironmentOptions :items="baseline.environments" />
          </el-select>
        </el-form-item>
        <div id="parameter-fields">
          <template v-for="(p, i) in plan.parameters" :key="p.name">
            <div v-if="plan.profile?.parameters[p.name]" class="muted">
              {{ p.name }} · 共享变量 {{ plan.profile.parameters[p.name] }} v{{ plan.profile.version }} ·
              {{ clearedBindings.has(p.name) ? '保存后解除绑定' : p.value == null ? '继承中' : '计划值覆盖' }}
              <el-button link :disabled="locked" @click="updateParameter(p, null, true)">恢复继承</el-button>
              <el-button link :disabled="locked" @click="updateParameter(p, null)">清空待补</el-button>
            </div>
            <ParameterField
              :index="i"
              :field-path="`parameters.${i}.value`"
              :parameter="p"
              :sources="parameterSources"
              :limits="baseline"
              :inherited="baseline.inheritedHeaders[p.name]"
              :environment-id="plan.environmentId"
              :disabled="locked"
              :environment-changed="plan.environmentId !== baseline.plan.environmentId"
              @change="updateParameter(p, $event)"
            />
          </template>
          <p v-if="!plan.parameters.length" class="muted">没有需要填写的参数。</p>
        </div>
      </div>
      <p class="muted">可填写输入、修改每步执行角色。执行前自动检查角色 token 及其他条件。</p>
    </el-card>
    <el-button v-if="legacy && !converting" @click="preview">预览旧数据转换</el-button>
    <GroupEditor
      v-if="!baseline.unsupported.length || converting"
      :rows="plan.dataRows"
      :parameters="plan.parameters"
      :steps="plan.steps"
      prefix="dataRows"
      :inherited="baseline.inheritedHeaders"
      :disabled="locked"
      @change="notice = '测试数据已修改，请保存并检查。'"
    />
    <WorkflowTasks :key="plan.id" :project-id="wb.workspace.projectId" :plan="plan" />
    <section class="card step-list">
      <h2 class="card-heading">
        <el-icon><List /></el-icon>
        执行步骤
        <span class="directory-count">{{ plan.steps.length }}</span>
      </h2>
      <Disclosure v-for="({ step, api, rows }, i) in steps" :key="step.id" class="plan-step">
        <template #title>
          <span class="step-number">{{ i + 1 }}</span>
          <b>{{ step.name }}</b>
          <el-tag v-if="step.resource" type="warning">
            准备 {{ step.resource.name }} ·
            {{
              step.resource.policy === 'keep'
                ? '保留'
                : step.resource.policy === 'manual'
                  ? '手动清理'
                  : '自动清理'
            }}
          </el-tag>
          <el-tag disable-transitions>{{ api?.method }} {{ api?.path || step.apiId }}</el-tag>
          <span :data-step-role-badge="i"><RoleBadge :role="step.authRole" /></span>
          <el-tag disable-transitions v-if="step.alwaysRun">
            {{
              plan.steps.some((s) => s.resource?.cleanupStepId === step.id && s.resource.policy === 'manual')
                ? '仅手动清理'
                : '失败后清理'
            }}
          </el-tag>
          <el-tag v-if="step.validateResponse">响应结构</el-tag>
          <el-tag v-if="step.attachment">
            {{ step.attachment.format.toUpperCase() }} 内容 {{ step.attachment.sheet }}
          </el-tag>
          <el-tag v-if="step.lookup" type="warning">查找并复用</el-tag>
          <el-tag v-if="step.onlyWhenCreated">仅新建时执行</el-tag>
          <el-tag v-if="step.transition">
            {{ step.transition.rejected ? '拒绝后状态不变' : '状态流转' }} · {{ step.transition.from }} →
            {{ step.transition.to }}
          </el-tag>
          <el-tag disable-transitions v-if="step.poll">等待完成</el-tag>
          <el-tag disable-transitions v-if="step.kind === 'download'">下载校验</el-tag>
        </template>
        <el-alert v-if="step.kind === 'manual'" type="warning" :closable="false" :title="step.instructions" />
        <el-form-item v-else class="step-role-field" label="执行角色">
          <el-select
            :data-step-role="i"
            :aria-label="'第' + (i + 1) + '步执行角色'"
            :disabled="locked"
            :model-value="step.authRole || ''"
            :empty-values="[null, undefined]"
            @change="updateRole(step, $event)"
          >
            <el-option
              v-for="option in roles(step.authRole)"
              :key="option.value"
              :value="option.value"
              :label="option.name"
            />
          </el-select>
          <small class="muted">可手动更正 AI 选择的角色，保存后按所选环境的角色 token 执行。</small>
        </el-form-item>
        <p v-if="step.lookup">
          在 {{ step.lookup.matchesPath }} 唯一匹配时读取 {{ step.lookup.idPath }}，仅空数组执行
          {{ step.lookup.createStepId }}。复用时跳过对应清理。
        </p>
        <p v-if="step.onlyWhenCreated">仅在 {{ step.onlyWhenCreated }} 新建成功后执行。</p>
        <p v-if="step.transition">
          在 {{ step.transition.beforeStepId }} 和 {{ step.transition.afterStepId }} 分别校验
          {{ step.transition.path }} 的操作前后状态。
        </p>
        <h4>请求参数</h4>
        <el-table v-if="rows.length" :data="rows" size="small">
          <el-table-column label="参数路径" prop="path" min-width="120" />
          <el-table-column label="参数值" min-width="160">
            <template #default="{ row }">
              <code>{{ row.display }}</code>
            </template>
          </el-table-column>
        </el-table>
        <p v-else class="muted">无额外参数，使用执行环境的公共配置。</p>
        <template v-if="step.extract.length">
          <h4>传递给后续步骤</h4>
          <ul>
            <li v-for="x in step.extract" :key="x.name">
              从
              <code>{{ x.jsonPath }}</code>
              提取
              <b>{{ x.name }}</b>
            </li>
          </ul>
        </template>
        <h4>检查项</h4>
        <ul>
          <li v-for="(a, j) in step.assertions" :key="j">
            {{
              a.message ||
              [
                a.kind === 'httpStatus' ? 'HTTP状态' : a.path || '响应内容',
                a.operator,
                json(a.expected),
              ].join(' ')
            }}
          </li>
          <li v-if="!step.assertions.length">无检查项，请让智能体补充</li>
        </ul>
      </Disclosure>
    </section>
  </el-form>
  <p v-else class="muted">正在读取计划…</p>
</template>
