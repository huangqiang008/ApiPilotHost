<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ElButton, ElInput, ElOption, ElSelect, ElCheckbox, ElDialog } from 'element-plus'
import { part, request } from '../api/http'
import { showError, toast } from '../composables/useNotifications'

interface Profile {
  id: string
  version: number
  name: string
  environmentId: string
  variables: Record<string, unknown>
  headers: Record<string, string>
  defaultRole?: string
}
interface Item {
  id: string
  name: string
  category: string
  environmentId: string
  parameters: string[]
  profile?: { id: string; version: number; parameters: Record<string, string>; useRole: boolean }
  source?: string
  version?: string
  state: string
  order: { id: string; name: string; stage: string; authRole: string; policy?: string }[]
}
interface Catalog {
  projectId: string
  profiles: Profile[]
  plans: Item[]
}
interface Preview {
  revision: string
  changes: string[]
  saved: boolean
}
const props = defineProps<{ projectId: string; environmentId?: string; disabled?: boolean }>()
const emit = defineEmits<{ saved: [] }>()
const data = ref<Catalog>()
const selected = ref<string[]>([])
const busy = ref(false)
const choice = ref('')
const mapping = ref<Record<string, string>>({})
const role = ref(false)
const name = ref(''),
  defaultRole = ref(''),
  variables = ref('{}'),
  headers = ref('{}')
const catalog = computed(
  () =>
    data.value?.profiles.filter((p) => !props.environmentId || p.environmentId === props.environmentId) ?? [],
)
const key = (p: Profile) => p.id + '/' + p.version
const current = computed(() => catalog.value.find((p) => key(p) === choice.value))
const items = computed(
  () =>
    data.value?.plans.filter((p) => !props.environmentId || p.environmentId === props.environmentId) ?? [],
)
const targets = computed(() => items.value.filter((p) => selected.value.includes(p.id)))
const updates = computed(() => {
  const latest = new Map<string, Profile>()
  for (const p of catalog.value) {
    if ((latest.get(p.id)?.version ?? 0) < p.version) latest.set(p.id, p)
  }
  const available = new Map<string, Profile>()
  for (const item of items.value) {
    if (!item.profile) continue
    const p = latest.get(item.profile.id)
    if (p && p.environmentId === item.environmentId && p.version > item.profile.version)
      available.set(item.id, p)
  }
  return available
})
const upgrade = computed(() => {
  const first = updates.value.get(targets.value[0]?.id)
  return first && targets.value.every((item) => updates.value.get(item.id) === first) ? first : undefined
})
const problem = ref('')
const fields = computed(
  () =>
    targets.value[0]?.parameters.filter((k) => targets.value.every((p) => p.parameters.includes(k))) ?? [],
)
const review = ref<Preview>()
let payload: Record<string, unknown> = {}
const open = ref(false)
const dialog = ref(false)
function edit(id: string) {
  choice.value = id
  const profile = current.value
  name.value = profile?.name ?? ''
  defaultRole.value = profile?.defaultRole ?? ''
  variables.value = JSON.stringify(profile?.variables ?? {}, null, 2)
  headers.value = JSON.stringify(profile?.headers ?? {}, null, 2)
  mapping.value = {}
  role.value = false
}
async function load() {
  const project = props.projectId
  problem.value = ''
  try {
    busy.value = true
    const result = await request<Catalog>('reuse?projectId=' + part(project))
    if (result.projectId !== props.projectId) return
    data.value = result
    selected.value = []
    edit('')
  } catch (e) {
    showError(e)
  } finally {
    busy.value = false
  }
}
watch(
  () => [props.projectId, props.environmentId],
  () => {
    data.value = undefined
    dialog.value = false
    if (open.value) void load()
  },
)
async function preview(action: string, plan?: Item) {
  try {
    busy.value = true
    problem.value = ''
    const p = action === 'upgrade' ? upgrade.value : current.value
    const env = plan?.environmentId ?? props.environmentId ?? targets.value[0]?.environmentId
    if (!env || (action === 'bind' && p?.environmentId !== env)) throw Error('请先选择同环境的计划和配置')
    payload = {
      projectId: props.projectId,
      environmentId: env,
      action,
      planIds: plan ? [plan.id] : selected.value.slice(),
      id: p?.id,
      version: p?.version ?? 0,
      useRole: action === 'bind' && role.value,
      parameters:
        action === 'bind'
          ? Object.fromEntries(
              Object.entries(mapping.value).filter(([k, v]) => fields.value.includes(k) && v),
            )
          : undefined,
      draft:
        action === 'publish'
          ? {
              name: name.value,
              defaultRole: defaultRole.value || null,
              variables: JSON.parse(variables.value),
              headers: JSON.parse(headers.value),
            }
          : undefined,
    }
    review.value = await request<Preview>('reuse', 'POST', payload)
    dialog.value = true
  } catch (e) {
    problem.value = e instanceof Error ? e.message : '预览失败'
  } finally {
    busy.value = false
  }
}
async function apply() {
  if (!review.value || props.disabled || props.projectId !== payload.projectId) return
  try {
    busy.value = true
    const result = await request<Preview>('reuse', 'POST', {
      ...payload,
      previewRevision: review.value.revision,
    })
    if (!result.saved) throw Error('未能保存，请重新预览')
    dialog.value = false
    await load()
    toast('已保存，未执行任何请求')
    emit('saved')
  } catch (e) {
    showError(e)
  } finally {
    busy.value = false
  }
}
function toggle(e: Event) {
  open.value = (e.target as HTMLDetailsElement).open
  if (open.value) void load()
}
function label(item: Item) {
  const found = catalog.value.find((p) => p.id === item.profile?.id && p.version === item.profile.version)
  const update = updates.value.get(item.id)
  if (!found) return item.profile ? '配置需核对' : '未绑定'
  return found.name + ' v' + found.version + (update ? ' · 有可用更新 v' + update.version : '')
}
</script>

<template>
  <details class="card reuse" @toggle="toggle">
    <summary>{{ environmentId ? '共享配置版本' : '共享配置绑定与准备模板更新' }}</summary>
    <p v-if="disabled" class="muted">请先保存输入后再更新绑定。</p>
    <template v-if="data">
      <p class="muted">
        {{
          environmentId
            ? '只填写普通业务值。凭据、登录参数、文件及签名仍在环境中管理。发布后旧计划沿用原版本。'
            : '勾选使用同一共享配置的计划可预览升级，保留各自的参数映射和角色选择。重新绑定会替换原设置，选择旧版本可回退。'
        }}
      </p>
      <el-select
        :model-value="choice"
        :placeholder="environmentId ? '新建配置' : '选择配置版本'"
        @change="edit"
      >
        <el-option v-if="environmentId" label="新建配置" value="" />
        <el-option
          v-for="p in catalog"
          :key="key(p)"
          :label="p.environmentId + ' / ' + p.name + ' v' + p.version"
          :value="key(p)"
        />
      </el-select>
      <template v-if="environmentId">
        <label>
          配置名称
          <el-input v-model="name" maxlength="80" />
        </label>
        <label>
          普通变量 · JSON 对象
          <el-input v-model="variables" type="textarea" :rows="4" />
        </label>
        <label>
          普通请求头 · JSON 对象
          <el-input v-model="headers" type="textarea" :rows="3" />
        </label>
        <label>
          默认角色名（可选）
          <el-input v-model="defaultRole" />
        </label>
        <el-button
          :disabled="
            busy ||
            !name.trim() ||
            (!!current && catalog.some((p) => p.id === current?.id && p.version > current.version))
          "
          @click="preview('publish')"
        >
          预览发布
        </el-button>
        <p v-for="p in items.filter((i) => i.profile)" :key="p.id">{{ p.name }} · {{ label(p) }}</p>
      </template>
      <template v-else>
        <div v-for="item in items" :key="item.id" class="reuse-row">
          <el-checkbox
            :model-value="selected.includes(item.id)"
            @change="
              (val) => (selected = val ? [...selected, item.id] : selected.filter((id) => id !== item.id))
            "
          >
            {{ item.environmentId }} / {{ item.category }} · {{ item.name }}
          </el-checkbox>
          <small>{{ label(item) }} {{ item.profile?.useRole ? ' · 继承角色' : '' }}</small>
          <small v-for="(source, param) in item.profile?.parameters" :key="param">
            {{ param }} ← {{ source }}
          </small>
          <details v-if="item.source">
            <summary>模板 {{ item.source }} · {{ item.version?.slice(0, 8) }} · {{ item.state }}</summary>
            <p>每个启用数据组独立执行，轮询只重复当前请求。</p>
            <ol>
              <li v-for="s in item.order" :key="s.id">
                {{ s.stage }} · {{ s.name || s.id }} {{ s.authRole }} {{ s.policy }}
              </li>
            </ol>
            <el-button
              v-if="item.state === '有可用更新'"
              :disabled="busy || disabled"
              @click="preview('refresh', item)"
            >
              检查更新差异
            </el-button>
          </details>
        </div>
        <template v-if="current && selected.length">
          <label v-for="field in fields" :key="field">
            {{ field }}
            <el-select v-model="mapping[field]" clearable placeholder="不继承共享值">
              <el-option v-for="(_, k) in current.variables" :key="k" :value="k" :label="String(k)" />
            </el-select>
          </label>
          <el-checkbox v-if="current.defaultRole" v-model="role">
            未指定身份时使用 {{ current.defaultRole }}
          </el-checkbox>
        </template>
        <div>
          <el-button v-if="upgrade" :disabled="busy || disabled" @click="preview('upgrade')">
            预览升级至 {{ upgrade.name }} v{{ upgrade.version }}
          </el-button>
          <el-button :disabled="busy || disabled || !selected.length || !current" @click="preview('bind')">
            预览绑定
          </el-button>
          <el-button :disabled="busy || disabled || !selected.length" @click="preview('detach')">
            预览解除
          </el-button>
        </div>
      </template>
      <div v-if="problem" role="alert" class="reuse-problem">{{ problem }}</div>
    </template>
    <el-dialog v-model="dialog" title="核对变更" append-to-body width="min(620px, 94vw)">
      <div style="max-height: 55vh; overflow: auto">
        <p v-for="(line, i) in review?.changes" :key="i">{{ line }}</p>
      </div>
      <template #footer>
        <el-button @click="dialog = false">取消</el-button>
        <el-button type="primary" :disabled="busy || disabled" @click="apply">确认保存</el-button>
      </template>
    </el-dialog>
  </details>
</template>
<style scoped>
.reuse {
  padding: 16px;
  margin: 12px 0;
  overflow-wrap: anywhere;
}
.reuse-problem {
  white-space: pre-wrap;
  color: var(--el-color-danger);
  margin-top: 8px;
}
summary {
  cursor: pointer;
  font-weight: 600;
}
.reuse-row,
label {
  display: block;
  padding: 8px 0;
  margin-bottom: 8px;
  border-bottom: 1px solid var(--el-border-color-light);
}
small {
  margin-left: 12px;
}
</style>
