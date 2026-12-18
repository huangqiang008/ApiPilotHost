<script setup lang="ts">
import Disclosure from '../components/Disclosure.vue'
import { startExecution } from '../api/executions'
import { getPreparation, savePreparation } from '../api/preparations'
import { computed, ref, shallowRef, onMounted, nextTick } from 'vue'
import {
  ElButton,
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
import PlanDesign from '../components/PlanDesign.vue'
import ParameterField from '../components/ParameterField.vue'
import EnvironmentOptions from '../components/EnvironmentOptions.vue'
const { clearMessage, toast } = useNotifications()
const { id } = defineProps<{ id: string }>()
const wb = useWorkbench(),
  epoch = wb.planTab?.epoch
const baseline = shallowRef<Preparation>(),
  plan = ref<Plan>(),
  busy = ref(false),
  notice = ref(''),
  version = ref(0)
const form = ref<FormInstance>(),
  readiness = ref<HTMLElement>()
const locked = computed(() => !!baseline.value?.unsupported.length || busy.value)
const env = computed(() => baseline.value?.environments.find((e) => e.id === plan.value?.environmentId))
const steps = computed(() =>
  plan.value?.steps.map((step) => ({
    step,
    api: step.apiSnapshot ?? wb.workspace.apis.find((a) => a.id === step.apiId),
    rows: inputRows(step.input),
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
  baseline.value = result
  plan.value = clone(result.plan)
  wb.workspace = { ...wb.workspace, plans: wb.workspace.plans.map((p) => (p.id === id ? result.plan : p)) }
  notice.value = ''
  version.value++
  return true
}
onMounted(async () => {
  accept(await getPreparation(id))
})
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
  const payload = {
    projectId,
    revision,
    environmentRevision,
    environmentId: draft.environmentId,
    authRoles,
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
        `向 ${env.value.baseUrl} 执行“${result.plan.name}”？\n可能创建、修改或删除测试数据。`,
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
function updateParameter(p: Parameter, value: unknown) {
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
    label-position="top"
    :validate-on-rule-change="false"
    scroll-to-error
    v-if="plan && baseline"
    :key="version"
    ref="form"
    :model="plan"
    @submit.prevent
  >
    <div class="section-head">
      <h1>{{ plan.name }}</h1>
      <el-tag disable-transitions>{{ plan.steps.length }} 步</el-tag>
      <el-button
        type="danger"
        plain
        id="delete-plan"
        :disabled="wb.deleting || busy"
        @click="wb.remove('plans', [id])"
      >
        删除计划
      </el-button>
    </div>
    <Disclosure class="plan-description">
      <template #title>
        计划说明
        <span class="muted collapse-hint">（点击展开）</span>
      </template>
      <p class="desc">{{ plan.description || '此计划由智能体生成。' }}</p>
    </Disclosure>
    <PlanDesign :plan="plan" />
    <div ref="readiness" id="readiness">
      <el-alert
        :closable="false"
        :type="notice || baseline.errors.length ? 'warning' : 'success'"
        show-icon
        :title="notice || (baseline.errors.length ? '执行前需处理' : '执行条件已就绪')"
        :description="notice ? '' : baseline.errors.join('\n')"
      />
      <el-alert
        v-if="baseline.unsupported.length"
        :closable="false"
        type="warning"
        title="当前计划需要整理后才能运行。原步骤和数据完整保留，不会跳过必要检查。"
      />
    </div>
    <el-card shadow="never" class="card">
      <h2>执行准备</h2>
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
        <ParameterField
          v-for="(p, i) in plan.parameters"
          :key="p.name"
          :index="i"
          :field-path="`parameters.${i}.value`"
          :parameter="p"
          :plan="plan"
          :limits="baseline"
          :inherited="baseline.inheritedHeaders[p.name]"
          :disabled="locked"
          :environment-changed="plan.environmentId !== baseline.plan.environmentId"
          @change="updateParameter(p, $event)"
        />
        <p v-if="!plan.parameters.length" class="muted">没有需要填写的参数。</p>
      </div>
      <div class="actions">
        <el-button id="save-inputs" :disabled="locked" @click="save()">保存输入</el-button>
        <el-button id="execute-plan" type="primary" :disabled="locked" @click="save(true)">
          {{ baseline.unsupported.length ? '需整理后执行' : '执行测试' }}
        </el-button>
      </div>
      <p class="muted">可填写输入、修改每步执行角色。执行前自动检查角色 token 及其他条件。</p>
    </el-card>
    <h3>执行步骤</h3>
    <Disclosure v-for="({ step, api, rows }, i) in steps" :key="step.id" class="card plan-step">
      <template #title>
        <b>{{ i + 1 }}. {{ step.name }}</b>
        <el-tag disable-transitions>{{ api?.method }} {{ api?.path || step.apiId }}</el-tag>
        <span :data-step-role-badge="i"><RoleBadge :role="step.authRole" /></span>
        <el-tag disable-transitions v-if="step.alwaysRun">失败后清理</el-tag>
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
            [a.kind === 'httpStatus' ? 'HTTP状态' : a.path || '响应内容', a.operator, json(a.expected)].join(
              ' ',
            )
          }}
        </li>
        <li v-if="!step.assertions.length">无检查项，请让智能体补充</li>
      </ul>
    </Disclosure>
  </el-form>
  <p v-else class="muted">正在读取计划…</p>
</template>
