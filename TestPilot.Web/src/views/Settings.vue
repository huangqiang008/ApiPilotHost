<script setup lang="ts">
import ReusePanel from '../components/ReusePanel.vue'
import Disclosure from '../components/Disclosure.vue'
import { saveEnvironment as updateEnvironment, testLogin } from '../api/environments'
import { apiDetail } from '../api/directory'
import { debugModel, type DebugField } from '../utils/apiDebug'
import { accountInput, loginAccount, loginDraft } from '../utils/login'
import AuthApiSelect from '../components/AuthApiSelect.vue'
import SigningEditor from '../components/SigningEditor.vue'
import { signingDraft, matchesSigning } from '../utils/signing'
import LoginFields from '../components/LoginFields.vue'
import { addProject, updateProject } from '../api/projects'
import {
  ElButton,
  ElInput,
  ElSelect,
  ElOption,
  ElCard,
  ElFormItem,
  ElForm,
  ElInputNumber,
} from 'element-plus'
import { computed, nextTick, ref, watch } from 'vue'
import { useWorkbench } from '../stores/workbench'
import { useNotifications, askProjectName, confirmAction, showError } from '../composables/useNotifications'
import { clone, json, statusText } from '../utils/display'
import type { Environment, Project } from '../types'
import EnvironmentOptions from '../components/EnvironmentOptions.vue'
const { toast, clearMessage } = useNotifications()
const wb = useWorkbench()
function normalizedProject(): Project {
  const current = clone(wb.project!)
  return {
    ...current,
    // 兼容旧服务器返回的项目摘要。已有源码绑定按旧逻辑视为服务器读取。
    sourceMode: current.sourceMode || (current.sourcePath ? 'server' : 'client'),
  }
}
const project = ref<Project>(normalizedProject()),
  busy = ref(false)
function edit(e: Environment) {
  const headers = { ...e.headers }
  const key = Object.keys(headers).find((k) => k.toLowerCase() === 'token')
  const token = key ? headers[key] : ''
  if (key) delete headers[key]
  return {
    id: e.id,
    projectId: wb.workspace.projectId,
    revision: wb.workspace.environmentRevision,
    name: e.name,
    baseUrl: e.baseUrl,
    signing: signingDraft(e.signing),
    signingConfigured: !!e.signing,
    token,
    headers: json(headers),
    variables: json(e.variables || {}),
    auth: loginDraft(e),
    account: loginAccount(e),
    mode: e.authentication?.noDefault
      ? 'none'
      : e.authentication?.login?.roles.includes('')
        ? 'auto'
        : 'fixed',
    roles: clone(e.roleCredentials || []).map((r) => ({ ...r, account: loginAccount(e, r.role) })),
  }
}
function create() {
  const id =
    'env_' +
    Array.from(crypto.getRandomValues(new Uint8Array(16)), (n) => n.toString(16).padStart(2, '0')).join('')
  return edit({
    id,
    name: '测试环境',
    baseUrl: 'http://localhost:8001',
    headers: {},
    variables: {},
    roleCredentials: [],
  })
}
const form = ref(wb.workspace.environments.length ? edit(wb.workspace.environments[0]) : create())
const needsLogin = computed(
  () => form.value.mode === 'auto' || form.value.roles.some((r) => r.account.automatic),
)
const loginPath = ref('')
const apiFields = ref<DebugField[]>([])
const loginFields = computed(() =>
  apiFields.value.filter(
    (f) =>
      f.section !== 'headers' ||
      (!(
        form.value.signing.enabled &&
        matchesSigning(form.value.signing, loginPath.value) &&
        form.value.signing.headerNames.some((name) => name.toLowerCase() === f.name.toLowerCase())
      ) &&
        f.name.toLowerCase() !== form.value.auth.settings.headerName.trim().toLowerCase()),
  ),
)
const loadingLogin = ref(false)
watch(
  () => [form.value, form.value.auth.settings.apiId] as const,
  async ([e, id], previous, onCleanup) => {
    let active = true
    onCleanup(() => {
      active = false
    })
    apiFields.value = []
    loadingLogin.value = false
    if (previous && e === previous[0] && id !== previous[1]) {
      for (const a of [e.account, ...e.roles.map((r) => r.account)])
        Object.assign(a, loginAccount(), { automatic: a.automatic })
    }
    if (!id) return
    loadingLogin.value = true
    try {
      const { api } = await apiDetail(e.projectId, id)
      if (active && api) {
        loginPath.value = api.path
        apiFields.value = debugModel(api, wb.workspace.schemas).fields.filter((f) =>
          ['body', 'query', 'headers'].includes(f.section),
        )
      }
    } catch (error) {
      if (active) showError(error)
    } finally {
      if (active) loadingLogin.value = false
    }
  },
  { immediate: true },
)
function pick(id: string) {
  const env = wb.workspace.environments.find((e) => e.id === id)
  if (env) form.value = edit(env)
}
watch(
  () => wb.requiredRoles,
  async (target) => {
    if (!target || target.projectId !== wb.workspace.projectId) return
    if (form.value.id !== target.environmentId) {
      const existing = wb.workspace.environments.find((e) => e.id === form.value.id)
      if (
        (!existing || json(form.value) !== json(edit(existing))) &&
        !(await confirmAction('切换环境会放弃当前环境草稿，是否继续？', '切换环境'))
      ) {
        wb.requiredRoles = undefined
        return
      }
      if (wb.requiredRoles !== target || wb.workspace.projectId !== target.projectId) return
      pick(target.environmentId)
    }
    if (form.value.id !== target.environmentId) return
    for (const role of target.roles) {
      if (form.value.roles.some((r) => r.role.toLowerCase() === role.toLowerCase())) continue
      form.value.roles.push({
        role,
        headerName: 'token',
        prefix: '',
        token: '',
        account: { ...loginAccount(), automatic: form.value.mode === 'auto' },
      })
    }
    await nextTick()
    document.getElementById('role-credentials')?.scrollIntoView({ block: 'start' })
  },
  { immediate: true },
)
async function saveEnvironment(testRole?: string) {
  const e = form.value
  const headers = JSON.parse(e.headers),
    variables = JSON.parse(e.variables)
  if ([headers, variables].some((x) => !x || typeof x !== 'object' || Array.isArray(x)))
    throw Error('请求头和变量须为JSON对象')
  if (Object.keys(headers).some((k) => k.toLowerCase() === 'token')) throw Error('请在公共token栏填写token')
  if (e.mode === 'fixed' && e.token) headers.token = e.token
  // 前缀可能带有有意义的尾部空格，仅去除角色和请求头名称周围的空白。
  const roleCredentials = e.roles.map(({ account, ...r }) => ({
    ...r,
    token: account.automatic ? '' : r.token,
    role: r.role.trim(),
    headerName: r.headerName.trim(),
  }))
  const settings = e.auth.settings
  if (needsLogin.value && !settings.apiId) throw Error('请先选择登录接口')
  const accounts = [
    ...(e.mode === 'auto' ? [{ role: '', account: e.account }] : []),
    ...e.roles.filter((r) => r.account.automatic).map((r) => ({ role: r.role.trim(), account: r.account })),
  ]
    .filter((a) => testRole === undefined || a.role === testRole)
    .map((a) => ({ role: a.role, input: accountInput(a.account, loginFields.value) }))
  busy.value = true
  clearMessage()
  try {
    const data = {
      name: e.name,
      baseUrl: e.baseUrl,
      signing: {
        enabled: e.signing.enabled,
        pathPrefix: e.signing.pathPrefix.trim(),
        excludedSuffix: e.signing.excludedSuffix.trim(),
        script: e.signing.enabled ? e.signing.script : '',
        clearSecret: e.signing.clearSecret,
        secret: e.signing.enabled && !e.signing.clearSecret ? e.signing.secret || undefined : undefined,
      },
      headers,
      variables,
      roleCredentials,
      authentication: {
        noDefault: e.mode === 'none',
        exemptApiIds: e.auth.exempt,
        login: needsLogin.value
          ? { ...settings, headerName: settings.headerName.trim(), accounts }
          : undefined,
      },
    }
    if (testRole !== undefined) {
      if (
        !(await confirmAction(
          '将使用当前填写的“' +
            (testRole || '默认身份') +
            '”向 ' +
            new URL(e.baseUrl).origin +
            ' 发送登录请求 ' +
            settings.apiId +
            '，不会保存设置。',
          '确认登录',
        ))
      )
        return
      const result = await testLogin(e.id, e.projectId, e.revision, testRole, data)
      toast(result.message, result.passed ? 'info' : 'error')
      return
    }
    await updateEnvironment(e.id, e.projectId, e.revision, data)
    await wb.load()
    pick(e.id)
    if (wb.requiredRoles?.projectId === e.projectId && wb.requiredRoles.environmentId === e.id) {
      wb.requiredRoles = undefined
      await wb.navigate('plans', 'inputs')
    }
    toast('环境已保存')
  } finally {
    busy.value = false
  }
}
async function saveProject() {
  busy.value = true
  try {
    const p = project.value
    await updateProject(p.id, {
      revision: p.revision,
      name: p.name.trim(),
      sourcePath: p.sourcePath?.trim() || null,
      sourceMode: p.sourceMode || 'client',
    })
    if ((await wb.load()) && wb.project?.id === p.id) project.value = normalizedProject()
    toast('项目已保存')
  } finally {
    busy.value = false
  }
}
async function createProject() {
  const name = await askProjectName()
  if (name) {
    const current = wb.workspace.projectId
    const created = await addProject({ name })
    if (wb.workspace.projectId === current) await wb.activate(created.id)
  }
}
</script>
<template>
  <h1>设置</h1>
  <el-card shadow="never" class="card">
    <h2>项目</h2>
    <el-form label-position="top" :model="project" @submit.prevent>
      <el-form-item label="名称">
        <el-input id="project-name" v-model="project.name" />
      </el-form-item>
      <el-form-item label="源码目录或Web项目文件">
        <el-input
          id="project-source"
          v-model="project.sourcePath"
          :placeholder="
            project.sourceMode === 'server'
              ? '服务器可访问的源码目录或 .csproj 文件'
              : '本地智能体可访问的绝对路径'
          "
        />
      </el-form-item>
      <el-form-item label="源码读取位置">
        <el-select id="project-source-mode" v-model="project.sourceMode">
          <el-option value="client" label="本地智能体读取（推荐）" />
          <el-option value="server" label="TestPilot 服务器读取（兼容旧项目）" />
        </el-select>
      </el-form-item>
      <el-form-item v-if="wb.project?.dataDirectory" label="测试数据目录">
        <el-input id="project-data" :model-value="wb.project.dataDirectory" readonly />
      </el-form-item>
      <div class="actions">
        <el-button id="new-project" :disabled="busy" @click="createProject">新建项目</el-button>
        <el-button id="save-project" :disabled="busy" @click="saveProject">保存项目设置</el-button>
      </div>
    </el-form>
  </el-card>
  <el-card shadow="never" class="card">
    <h2>执行环境</h2>
    <el-form label-position="top" :model="form" @submit.prevent>
      <el-form-item label="选择环境">
        <el-select id="environment-picker" :model-value="form.id" @change="pick">
          <EnvironmentOptions :items="wb.workspace.environments" />
        </el-select>
      </el-form-item>
      <div id="environment-fields" :key="form.id">
        <el-form-item label="名称">
          <el-input id="env-name" v-model="form.name" />
        </el-form-item>
        <el-form-item label="服务地址">
          <el-input id="env-url" v-model="form.baseUrl" type="url" />
        </el-form-item>
        <h3>公共认证</h3>
        <el-form-item label="认证方式">
          <el-select id="env-auth-mode" v-model="form.mode">
            <el-option value="none" label="不使用公共 Token" />
            <el-option value="fixed" label="固定 Token" />
            <el-option value="auto" label="自动登录获取 Token" />
          </el-select>
        </el-form-item>
        <el-form-item v-if="form.mode === 'fixed'" label="公共token">
          <el-input id="env-token" type="password" v-model="form.token" autocomplete="off" />
          <small class="muted">未指定角色的步骤沿用此配置。</small>
        </el-form-item>
        <el-form-item label="免认证接口">
          <AuthApiSelect id="env-exempt" v-model="form.auth.exempt" :project="form.projectId" multiple />
          <small class="muted">
            这些接口不自动携带公共凭据或角色 Token。登录接口自动排除，动态签名仍按路径生效。
          </small>
        </el-form-item>
        <template v-if="needsLogin">
          <h3>自动登录规则</h3>
          <p class="muted">
            默认身份和自动登录角色共用规则，分别填写账号。登录参数在数据库中明文保存，保存后不回显。返回的
            Token 仅在服务内存中缓存。
          </p>
          <el-form-item label="登录接口">
            <AuthApiSelect id="env-login-api" v-model="form.auth.settings.apiId" :project="form.projectId" />
          </el-form-item>
          <div class="login-settings">
            <el-form-item label="Token 提取路径">
              <el-input
                id="env-token-path"
                v-model="form.auth.settings.tokenPath"
                placeholder="$.data.token"
              />
            </el-form-item>
            <el-form-item label="有效期（分钟）">
              <el-input-number
                id="env-login-ttl"
                v-model="form.auth.settings.lifetimeMinutes"
                :min="1"
                :max="43200"
                :precision="0"
              />
            </el-form-item>
            <el-form-item label="成功条件路径（可选）">
              <el-input
                id="env-success-path"
                v-model="form.auth.settings.successPath"
                placeholder="如 $.code，留空仅检查 HTTP 和 Token"
              />
            </el-form-item>
            <el-form-item label="成功条件等于">
              <el-input
                id="env-success-value"
                v-model="form.auth.settings.successValue"
                placeholder="如 200 或 true"
              />
            </el-form-item>
            <el-form-item label="请求头名称">
              <el-input id="env-login-header" v-model="form.auth.settings.headerName" />
            </el-form-item>
            <el-form-item label="请求头前缀（可选）">
              <el-input
                id="env-login-prefix"
                v-model="form.auth.settings.prefix"
                placeholder="Authorization 使用 Bearer 加一个空格"
              />
            </el-form-item>
          </div>
          <LoginFields
            v-if="form.mode === 'auto' && form.auth.settings.apiId && !loadingLogin"
            :account="form.account"
            :fields="loginFields"
            :busy="busy"
            @test="saveEnvironment('')"
          />
        </template>
        <h3>角色认证</h3>
        <p class="muted">
          每个角色可独立选择固定 Token 或自动登录。同一环境的所有计划共用，切换环境后按角色名称重新匹配。
        </p>
        <div id="role-credentials">
          <el-card shadow="never" v-for="(role, i) in form.roles" :key="i" class="role-credential">
            <div class="role-credential-main">
              <el-form-item label="角色名称">
                <el-input data-role="role" v-model="role.role" placeholder="如：管理员、普通用户A" />
              </el-form-item>
              <el-form-item label="认证方式">
                <el-select data-role="mode" v-model="role.account.automatic">
                  <el-option :value="false" label="固定 Token" />
                  <el-option :value="true" label="自动登录" />
                </el-select>
              </el-form-item>
              <el-form-item v-if="!role.account.automatic" label="Token">
                <el-input
                  data-role="token"
                  type="password"
                  v-model="role.token"
                  autocomplete="off"
                  placeholder="可留空，执行前补充"
                />
              </el-form-item>
              <el-button data-remove-role @click="form.roles.splice(i, 1)">移除</el-button>
            </div>
            <template v-if="role.account.automatic">
              <LoginFields
                v-if="form.auth.settings.apiId && !loadingLogin"
                :account="role.account"
                :fields="loginFields"
                :busy="busy || !role.role.trim()"
                @test="saveEnvironment(role.role.trim())"
              />
              <p v-else class="muted">请先在上方“自动登录规则”中选择登录接口。</p>
            </template>
            <Disclosure v-else>
              <template #title>认证请求头（默认 token）</template>
              <div class="role-credential-main">
                <el-form-item label="请求头名称">
                  <el-input data-role="headerName" v-model="role.headerName" />
                </el-form-item>
                <el-form-item label="前缀">
                  <el-input
                    data-role="prefix"
                    v-model="role.prefix"
                    placeholder="Authorization 使用 Bearer 加一个空格"
                  />
                </el-form-item>
              </div>
            </Disclosure>
          </el-card>
        </div>
        <el-button
          id="add-role-credential"
          @click="
            form.roles.push({ role: '', token: '', prefix: '', headerName: 'token', account: loginAccount() })
          "
        >
          添加角色
        </el-button>
        <h3>公共配置</h3>
        <el-form-item label="其他公共请求头">
          <el-input type="textarea" id="env-headers" v-model="form.headers" class="code" :rows="3" />
        </el-form-item>
        <SigningEditor :draft="form.signing" :saved="form.signingConfigured" />
        <el-form-item label="环境变量">
          <el-input type="textarea" id="env-vars" v-model="form.variables" class="code" :rows="3" />
        </el-form-item>
      </div>
      <div class="actions">
        <el-button id="new-environment" @click="form = create()">新建环境</el-button>
        <el-button
          id="save-environment"
          type="primary"
          :disabled="busy || loadingLogin"
          @click="saveEnvironment()"
        >
          保存环境
        </el-button>
      </div>
    </el-form>
  </el-card>
  <ReusePanel
    v-if="wb.workspace.environments.some((e) => e.id === form.id)"
    :project-id="wb.workspace.projectId"
    :environment-id="form.id"
  />
  <h3>最近执行任务</h3>
  <p v-for="e in wb.workspace.executions.slice(0, 6)" :key="e.id">
    {{ e.name }} · {{ statusText(e.status) }}
    <el-button :data-monitor="e.id" @click="wb.monitorId = e.id">查看进度或结果</el-button>
  </p>
  <p v-if="!wb.workspace.executions.length" class="muted">暂无任务。</p>
</template>
<style scoped>
.login-settings {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(280px, 100%), 1fr));
  column-gap: 16px;
}
</style>
