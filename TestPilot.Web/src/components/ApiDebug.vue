<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import {
  ElButton,
  ElForm,
  ElInput,
  ElOption,
  ElSelect,
  ElTabs,
  ElTabPane,
  type FormInstance,
} from 'element-plus'
import { Delete, Plus, Promotion } from '@element-plus/icons-vue'
import { debugApi } from '../api/executions'
import { useWorkbench } from '../stores/workbench'
import { useApiDebug } from '../stores/apiDebug'
import { clearMessage, confirmAction, showError } from '../composables/useNotifications'
import {
  debugLimits,
  debugModel,
  fieldValues,
  inheritedHeader,
  locationNames,
  readJson,
  type DebugTab,
} from '../utils/apiDebug'
import { json } from '../utils/display'
import { matchesSigning } from '../utils/signing'
import type { Api } from '../types'
import ParameterField from './ParameterField.vue'
import EnvironmentOptions from './EnvironmentOptions.vue'
import ApiDebugResult from './ApiDebugResult.vue'

const { api } = defineProps<{ api: Api }>()
const wb = useWorkbench()
const workspace = wb.workspace
const debug = useApiDebug()
const model = debugModel(api, workspace.schemas)
const fields = ref(model.fields)
if (!workspace.environments.some((e) => e.id === debug.environmentId))
  debug.environmentId = workspace.environments[0]?.id || ''
const environment = computed(() => workspace.environments.find((e) => e.id === debug.environmentId))
const authRole = ref('')
watch(environment, () => {
  authRole.value = ''
})
const exemptHeader = computed(() => {
  const auth = environment.value?.authentication
  return auth?.login?.apiId === api.id || auth?.exemptApiIds.includes(api.id)
    ? (auth.login?.headerName ?? 'token').toLowerCase()
    : ''
})
const exempt = computed(
  () =>
    !!exemptHeader.value ||
    (!authRole.value && environment.value?.authentication?.noDefault) ||
    authRole.value === 'anonymous',
)
function optionalToken(section: string, name: string) {
  return section === 'headers' && name.toLowerCase() === exemptHeader.value
}
const automatic = computed(() => {
  const login = environment.value?.authentication?.login
  return !exempt.value && login?.roles.includes(authRole.value) ? login.headerName : ''
})
const headers = computed(() => {
  const env = environment.value
  const result = { ...env?.headers }
  if (!env) return result
  if (exempt.value || authRole.value || automatic.value) {
    const names = env.roleCredentials.map((r) => r.headerName.toLowerCase())
    for (const name of Object.keys(result))
      if (
        /^(authorization|proxy-authorization|cookie|set-cookie|x-api-key|loginToken|token)$/i.test(name) ||
        names.includes(name.toLowerCase())
      )
        delete result[name]
  }
  const role = env.roleCredentials.find((r) => r.role === authRole.value)
  if (automatic.value) result[automatic.value] = '自动登录'
  else if (!exempt.value && role?.token) result[role.headerName] = '角色认证'
  return result
})
const signedHeaders = computed(() => {
  const signing = environment.value?.signing
  if (!signing || !target.value || authRole.value === 'anonymous') return []
  return matchesSigning(signing, new URL(target.value).pathname) ? signing.headerNames : []
})
function generatedHeader(section: string, name: string) {
  return section === 'headers' && signedHeaders.value.some((h) => h.toLowerCase() === name.toLowerCase())
}
const writing = !['GET', 'HEAD', 'OPTIONS'].includes(api.method.toUpperCase())
const busy = ref(false)
let validating = false
const form = ref<FormInstance>()
const extraHeaders = ref<{ name: string; value: string }[]>([])
const bodyFields = computed(() => fields.value.filter((p) => p.tab === 'body'))
const raw = ref(!bodyFields.value.length)
const bodyText = ref('')
const formVersion = ref(0)
const tabs = [
  { name: 'params', label: '请求参数' },
  { name: 'headers', label: '请求头' },
  { name: 'body', label: '请求体' },
] as const
const tab = ref<DebugTab>(
  fields.value.some((p) => p.tab === 'params') ? 'params' : model.hasBody ? 'body' : 'params',
)
const resultPanel = ref<HTMLElement>()
const target = computed(() => {
  if (!environment.value) return ''
  let path = api.path
  for (const f of fields.value) {
    if (f.section === 'path' && f.value != null)
      path = path.replaceAll('{' + f.name + '}', encodeURIComponent(String(f.value)))
  }
  // 执行器以站点根路径解析目录路由。查询串在发送后显示脱敏结果。
  return new URL(environment.value.baseUrl).origin + (path.startsWith('/') ? path : '/' + path)
})
let disposed = false
onBeforeUnmount(() => {
  disposed = true
})
function fail(where: DebugTab, message: string): never {
  tab.value = where
  throw Error(message)
}
async function validate(scope = fields.value) {
  const paths = scope.map((f) => 'fields.' + fields.value.indexOf(f) + '.value')
  if (!paths.length) return
  if (
    !(await form.value!.validateField(paths, (_valid, errors) => {
      if (errors) tab.value = fields.value[Number(Object.keys(errors)[0].split('.')[1])].tab
    }))
  )
    throw Error('请检查标记的字段。')
}

async function toggleBody() {
  if (!raw.value) {
    await validate(bodyFields.value)
    const values = fieldValues(fields.value, 'body')
    bodyText.value = Object.keys(values).length ? json(values) : ''
  } else {
    const data = bodyText.value.trim() ? readJson(bodyText.value) : {}
    if (
      !data ||
      typeof data !== 'object' ||
      Array.isArray(data) ||
      Object.keys(data).some(
        (key) => !bodyFields.value.some((f) => f.name === key) || data[key] === null || data[key] === '',
      )
    )
      throw Error('表单无法完整表示当前内容，请继续使用 JSON 编辑。')
    for (const f of bodyFields.value) {
      const v = Object.hasOwn(data, f.name) ? data[f.name] : undefined
      if (
        v !== undefined &&
        (f.choices?.length
          ? !f.choices.some((c) => json(c) === json(v))
          : f.type === 'integer'
            ? !Number.isInteger(v)
            : (Array.isArray(v) ? 'array' : typeof v) !== f.type)
      )
        throw Error(f.name + ' 与表单类型不符，请继续使用 JSON 编辑。')
    }
    for (const f of bodyFields.value) f.value = Object.hasOwn(data, f.name) ? data[f.name] : null
    formVersion.value++
  }
  raw.value = !raw.value
}

function buildInput() {
  const input: Record<string, unknown> = {}
  for (const section of ['query', 'path', 'headers', 'cookies'] as const)
    input[section] = fieldValues(fields.value, section)
  const custom = new Map(Object.entries(input.headers as Record<string, unknown>))
  for (const name of custom.keys()) if (generatedHeader('headers', name)) custom.delete(name)
  const names = new Set([...custom.keys()].map((k) => k.toLowerCase()))
  for (const item of extraHeaders.value) {
    const name = item.name.trim()
    if (!name && !item.value) continue
    if (!name || !item.value) fail('headers', '请填写完整的请求头名称和值。')
    if (generatedHeader('headers', name)) fail('headers', '动态签名已自动生成请求头 ' + name)
    if (names.has(name.toLowerCase())) fail('headers', '请求头重复：' + name)
    names.add(name.toLowerCase())
    custom.set(name, item.value)
  }
  input.headers = Object.fromEntries(custom)
  if (model.hasBody) {
    if (!raw.value) {
      const values = fieldValues(fields.value, 'body')
      if (Object.keys(values).length || api.requestBodyRequired)
        input.body = model.binary ? values.file : values
    } else if (bodyText.value.trim()) {
      tab.value = 'body'
      input.body = model.plain ? bodyText.value : readJson(bodyText.value)
    }
  }
  for (const f of fields.value) {
    if (
      !f.required ||
      optionalToken(f.section, f.name) ||
      generatedHeader(f.section, f.name) ||
      inheritedHeader(f, headers.value)
    )
      continue
    if (f.section === 'body') {
      if (input.body == null && !api.requestBodyRequired) continue
      if (model.binary && input.body) continue
      if (
        input.body &&
        Object.hasOwn(input.body, f.name) &&
        (input.body as Record<string, unknown>)[f.name] != null
      )
        continue
    } else if (f.value != null || (f.section === 'headers' && names.has(f.name.toLowerCase()))) continue
    fail(f.tab, '请填写必填项 ' + f.name)
  }
  if (api.requestBodyRequired && input.body == null) fail('body', '请填写请求体。')
  return input
}

async function send() {
  const env = environment.value
  if (!env || busy.value || validating) return
  clearMessage()
  validating = true
  try {
    await validate(fields.value.filter((f) => f.tab !== 'body' || !raw.value))
    busy.value = true
    const payload = {
      projectId: workspace.projectId,
      environmentRevision: workspace.environmentRevision,
      apiId: api.id,
      authRole: authRole.value,
      environmentId: env.id,
      input: buildInput(),
    }
    if (new Blob([JSON.stringify(payload)]).size > debugLimits.maxPreparationBytes)
      throw Error('请求总量超过 100 MB，请减少文件或输入内容。')
    if (
      writing &&
      !(await confirmAction(
        '将向「' + env.name + '」发送 ' + api.method + ' 请求，可能更改业务数据。\n' + target.value,
        '确认发送',
      ))
    )
      return
    if (disposed || workspace !== wb.workspace || wb.apiId !== api.id || wb.view !== 'apis') return
    const response = await debugApi(payload)
    if (workspace.projectId !== wb.workspace.projectId) return
    debug.record(api.id, env.name, response)
    await nextTick()
    resultPanel.value?.scrollIntoView({ block: 'nearest' })
  } catch (e) {
    if (!disposed) showError(e)
  } finally {
    validating = false
    busy.value = false
  }
}
</script>
<template>
  <div class="api-debug">
    <section class="card api-section request-tabs">
      <div class="debug-target">
        <span>执行环境</span>
        <el-select
          id="debug-environment"
          v-model="debug.environmentId"
          :disabled="busy"
          placeholder="请先在项目设置中配置环境"
        >
          <EnvironmentOptions :items="workspace.environments" />
        </el-select>
        <el-button
          id="debug-send"
          type="primary"
          :icon="Promotion"
          :loading="busy"
          :disabled="!environment"
          @click="send"
        >
          发送请求
        </el-button>
        <code v-if="target" class="muted">{{ target }}</code>
        <div v-if="environment?.roleCredentials.length || environment?.authentication" class="debug-identity">
          <el-select
            id="debug-role"
            v-model="authRole"
            :disabled="busy"
            placeholder="默认认证"
            :empty-values="[null, undefined]"
          >
            <el-option label="默认认证" value="" />
            <el-option label="未登录" value="anonymous" />
            <el-option
              v-for="role in environment.roleCredentials"
              :key="role.role"
              :value="role.role"
              :label="role.role"
            />
          </el-select>
          <span v-if="exempt" class="muted">不自动携带 Token</span>
          <span v-else-if="automatic" class="muted">自动登录 · {{ automatic }}</span>
        </div>
      </div>
      <el-form
        :model="{ fields }"
        ref="form"
        label-position="top"
        :validate-on-rule-change="false"
        @submit.prevent
      >
        <el-tabs v-model="tab">
          <el-tab-pane
            v-for="t in tabs"
            :key="t.name"
            :name="t.name"
            :label="t.label"
            :disabled="t.name === 'body' && !model.hasBody"
          >
            <div class="debug-pane">
              <div v-if="t.name === 'headers'" class="debug-note muted">
                <span>
                  继承环境公共请求头{{
                    Object.keys(headers).length ? ' · ' + Object.keys(headers).join('、') : '（暂无）'
                  }}
                  <span v-if="signedHeaders.length">· 动态签名自动生成 {{ signedHeaders.join('、') }}</span>
                </span>
                <el-button
                  :icon="Plus"
                  link
                  type="primary"
                  :disabled="busy"
                  @click="extraHeaders.push({ name: '', value: '' })"
                >
                  添加请求头
                </el-button>
              </div>
              <div v-if="t.name === 'body'" class="debug-note muted">
                <code>{{ model.media }} {{ api.requestBodyRequired ? '· 必填' : '' }}</code>
                <el-button
                  v-if="model.canEditJson && bodyFields.length"
                  link
                  type="primary"
                  :disabled="busy"
                  @click="toggleBody"
                >
                  {{ raw ? '切换到表单' : '编辑 JSON' }}
                </el-button>
              </div>
              <el-input
                v-if="t.name === 'body' && raw"
                id="debug-body"
                type="textarea"
                v-model="bodyText"
                class="code"
                :rows="7"
                :disabled="busy"
                :placeholder="model.plain ? '输入文本' : '输入 JSON 请求体'"
              />
              <div v-else class="preparation-grid">
                <template v-for="(field, i) in fields" :key="i">
                  <ParameterField
                    v-if="field.tab === t.name && !generatedHeader(field.section, field.name)"
                    :key="t.name === 'body' ? formVersion : 0"
                    :parameter="field"
                    :index="i"
                    :field-path="'fields.' + i + '.value'"
                    :limits="debugLimits"
                    :field-label="
                      field.name +
                      ' · ' +
                      (t.name === 'body' ? '' : locationNames[field.section] + ' · ') +
                      field.type +
                      (field.required && !optionalToken(field.section, field.name) ? ' *' : '')
                    "
                    :placeholder="
                      optionalToken(field.section, field.name)
                        ? '免认证接口，无需填写'
                        : inheritedHeader(field, headers)
                          ? '已继承环境值，留空沿用'
                          : undefined
                    "
                    :disabled="busy"
                    :data-debug-field="field.section + '.' + field.name"
                    @change="field.value = $event"
                  />
                </template>
                <span v-if="t.name === 'params' && !fields.some((f) => f.tab === 'params')" class="muted">
                  此接口没有路径或查询参数。
                </span>
              </div>
              <template v-if="t.name === 'headers'">
                <div class="debug-header" v-for="(item, i) in extraHeaders" :key="i">
                  <el-input v-model="item.name" placeholder="请求头名称" :disabled="busy" />
                  <el-input
                    v-model="item.value"
                    :type="
                      /token|password|secret|authorization|cookie|api[-_]?key/i.test(item.name)
                        ? 'password'
                        : 'text'
                    "
                    autocomplete="off"
                    placeholder="本次请求值"
                    :disabled="busy"
                  />
                  <el-button
                    :icon="Delete"
                    aria-label="移除请求头"
                    text
                    :disabled="busy"
                    @click="extraHeaders.splice(i, 1)"
                  />
                </div>
              </template>
            </div>
          </el-tab-pane>
        </el-tabs>
      </el-form>
    </section>
    <div ref="resultPanel"><ApiDebugResult :api-id="api.id" :busy="busy" /></div>
  </div>
</template>

<style scoped>
.debug-target,
.debug-header {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) auto;
  align-items: center;
  gap: 10px;
}
.debug-target {
  padding: 16px 18px;
  border-bottom: 1px solid var(--line);
  font-size: 13px;
}
.debug-target code {
  grid-column: 1/-1;
  overflow-wrap: anywhere;
}
.debug-identity {
  grid-column: 1/-1;
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 12px;
}
.debug-identity .el-select {
  width: 180px;
}
.debug-pane {
  padding: 16px 18px 20px;
  border-top: 1px solid var(--line);
}
.debug-note {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  justify-content: space-between;
  overflow-wrap: anywhere;
}
.debug-note:not(:last-child) {
  margin-bottom: 12px;
}
.debug-header {
  grid-template-columns: minmax(0, 2fr) minmax(0, 3fr) auto;
  margin-top: 10px;
}
@container (max-width:560px) {
  .debug-target {
    grid-template-columns: minmax(0, 1fr) auto;
    padding: 12px;
  }
  .debug-target > span {
    grid-column: 1/-1;
  }
  .debug-pane {
    padding: 12px;
  }
}
</style>
