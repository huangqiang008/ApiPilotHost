<script setup lang="ts">
import Disclosure from './Disclosure.vue'
import { ElButton, ElInput, ElCheckbox, ElTag, ElFormItem } from 'element-plus'
import { ref } from 'vue'
import type { DataRow, Parameter, Step } from '../types'
import { clone, json } from '../utils/display'
const props = defineProps<{
  rows: DataRow[]
  parameters: Parameter[]
  steps?: Step[]
  disabled: boolean
  inherited: Record<string, string>
  prefix: string
}>()
const emit = defineEmits<{ change: [] }>()
const invalid = ref<Record<string, string>>({})
function add(source?: DataRow) {
  const id = 'group_' + Array.from(crypto.getRandomValues(new Uint32Array(4)), (n) => n.toString(16)).join('')
  const row: DataRow = source
    ? { ...clone(source), id, name: source.name + ' 副本' }
    : {
        id,
        name: '数据组 ' + (props.rows.length + 1),
        enabled: true,
        goal: '',
        evidence: '',
        values: {},
        assertions: {},
        allowInvalidInputSteps: [],
        pendingConfirmations: [],
      }
  props.rows.push(row)
  emit('change')
}
const overridden = (r: DataRow, p: Parameter) => Object.hasOwn(r.values, p.name)
const sensitive = (p: Parameter) =>
  props.inherited[p.name] || /token|password|secret|authorization|cookie|api[-_]?key/i.test(p.name)
function parse(row: DataRow, name: string, value: string, checks = false) {
  const key = row.id + '/' + name
  try {
    const result = JSON.parse(value)
    if (checks) {
      if (!Array.isArray(result)) throw Error()
      row.assertions[name.slice(1)] = result
    } else row.values[name] = result
    delete invalid.value[key]
  } catch {
    invalid.value[key] = value
  }
  emit('change')
}
function remove(index: number) {
  props.rows.splice(index, 1)
  emit('change')
}
function toggle(row: DataRow, p: Parameter) {
  if (overridden(row, p)) return reset(row, p.name)
  row.values[p.name] = clone(p.value ?? null)
  emit('change')
}
function reset(row: DataRow, name: string, clear = false) {
  delete invalid.value[row.id + '/' + name]
  if (clear) row.values[name] = null
  else delete row.values[name]
  emit('change')
}
function validate(_rule: unknown, _value: unknown, done: (e?: Error) => void) {
  done(
    props.rows.some((r) => Object.keys(invalid.value).some((k) => k.startsWith(r.id + '/')))
      ? new Error('请修正数据组中的 JSON')
      : undefined,
  )
}
</script>
<template>
  <section class="card group-editor">
    <div class="section-head">
      <h2>测试数据 · {{ rows.filter((r) => r.enabled).length }} / {{ rows.length }} 组启用</h2>
      <el-button v-if="steps" id="add-group" :disabled="disabled || rows.length >= 50" @click="add()">
        添加数据组
      </el-button>
    </div>
    <p class="muted" v-if="!rows.length">未配置数据组，使用公共输入执行一次。</p>
    <template v-else>
      <p class="muted">
        每组按相同步骤独立执行。覆盖值使用 JSON，空字符串填 ""。清空后该值待补，恢复继承会使用公共输入。
      </p>
      <el-form-item :prop="prefix" :rules="{ validator: validate }">
        <span>
          预计执行 {{ rows.filter((r) => r.enabled).length }} 组
          <span v-if="steps">· {{ rows.filter((r) => r.enabled).length * steps.length }} 步</span>
        </span>
      </el-form-item>
      <Disclosure v-for="(row, i) in rows" :key="row.id" :data-group="row.id">
        <template #title>
          <b>{{ i + 1 }}. {{ row.name }}</b>
          <el-tag :type="row.enabled ? 'success' : 'info'">{{ row.enabled ? '启用' : '停用' }}</el-tag>
          {{ row.goal }}
          <span v-if="row.pendingConfirmations?.length" class="fail">待确认</span>
        </template>
        <div class="group-body">
          <div v-if="steps" class="actions">
            <el-checkbox v-model="row.enabled" :disabled="disabled" @change="emit('change')">
              启用
            </el-checkbox>
            <el-button :disabled="disabled || rows.length >= 50" @click="add(row)">复制</el-button>
            <el-button :disabled="disabled" link type="danger" @click="remove(i)">移除</el-button>
            <small class="muted">{{ row.id }}</small>
          </div>
          <template v-if="steps">
            <div class="group-label">
              组名
              <el-input v-model="row.name" :disabled="disabled" maxlength="120" @input="emit('change')" />
            </div>
            <div class="group-label">
              验证目标
              <el-input v-model="row.goal" :disabled="disabled" @input="emit('change')" />
            </div>
            <div class="group-label">
              依据
              <el-input
                v-model="row.evidence"
                :disabled="disabled"
                placeholder="需求编号、用例或源码位置"
                @input="emit('change')"
              />
            </div>
          </template>
          <p class="fail" v-for="p in row.pendingConfirmations" :key="p">待确认 · {{ p }}</p>
          <div v-for="p in parameters" :key="p.name" class="group-field">
            <strong>{{ p.name }}</strong>
            <span v-if="sensitive(p)">使用环境或公共凭据</span>
            <span v-else-if="p.type === 'file'">复用公共文件</span>
            <template v-else>
              <span v-if="!overridden(row, p)">继承 · {{ json(p.value) ?? '待补' }}</span>
              <div v-else>
                <el-input
                  :data-group-value="p.name"
                  :disabled="disabled"
                  :model-value="invalid[row.id + '/' + p.name] ?? json(row.values[p.name])"
                  @input="parse(row, p.name, $event)"
                />
                <small v-if="invalid[row.id + '/' + p.name] != null" class="fail">JSON 无效</small>
                <small v-else>{{ row.values[p.name] === null ? '待补' : '覆盖' }}</small>
              </div>
              <div>
                <el-button link :disabled="disabled" @click="toggle(row, p)">
                  {{ overridden(row, p) ? '恢复继承' : '覆盖' }}
                </el-button>
                <el-button link :disabled="disabled" @click="reset(row, p.name, true)">清空</el-button>
              </div>
            </template>
          </div>
          <Disclosure v-for="s in steps" :key="s.id">
            <template #title>
              {{ s.name }} · 公共 {{ s.assertions.length }} 项，组内
              {{ row.assertions[s.id]?.length || 0 }} 项
            </template>
            <pre>{{ json(s.assertions) }}</pre>
            <div class="group-label">
              追加断言（JSON 数组）
              <el-input
                type="textarea"
                autosize
                :disabled="disabled"
                :model-value="invalid[row.id + '/@' + s.id] ?? json(row.assertions[s.id] ?? [])"
                @input="parse(row, '@' + s.id, $event, true)"
              />
            </div>
            <small class="fail" v-if="invalid[row.id + '/@' + s.id] != null">须填写 JSON 数组</small>
          </Disclosure>
        </div>
      </Disclosure>
    </template>
  </section>
</template>
<style scoped>
.group-editor {
  container-type: inline-size;
}
.disclosure {
  border-top: 1px solid var(--el-border-color-lighter);
}
.group-body {
  border: 0;
  min-width: 0;
  padding: 0 0 12px;
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 10px;
  overflow-wrap: anywhere;
}
.group-field {
  display: grid;
  grid-template-columns: minmax(80px, 1fr) minmax(0, 2fr) auto;
  gap: 10px;
  align-items: center;
}
.group-label {
  display: grid;
  grid-template-columns: minmax(80px, 20%) minmax(0, 1fr);
  align-items: center;
}
@container (max-width: 360px) {
  .group-field,
  .group-label {
    grid-template-columns: minmax(0, 1fr);
    gap: 4px;
  }
}
pre {
  white-space: pre-wrap;
}
</style>
