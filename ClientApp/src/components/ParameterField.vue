<script setup lang="ts">
import { computed, ref, onBeforeUnmount } from 'vue'
import { ElInput } from 'element-plus'
import { useWorkbench } from '../stores/workbench'
import { fileInfo, parameterType, parseValue } from '../utils/parameters'
import { json } from '../utils/display'
import type { Limits, Parameter, Plan } from '../types'
const props = defineProps<{
  parameter: Parameter
  plan?: Plan
  index: number
  limits: Limits
  inherited?: string
  environmentChanged?: boolean
  disabled: boolean
}>()
const emit = defineEmits<{ change: [value: unknown] }>()
const p = props.parameter,
  type = parameterType(p, props.plan, useWorkbench().workspace)
const structured = type === 'array' || type === 'object'
const numeric = type === 'integer' || type === 'number'
const inputType = structured
  ? 'textarea'
  : numeric
    ? 'number'
    : /token|password|secret/i.test(p.name)
      ? 'password'
      : 'text'
const choiceIndex = p.choices?.findIndex((c) => json(c) === json(p.value)) ?? -1
const raw = ref(
  p.choices?.length
    ? choiceIndex < 0
      ? ''
      : String(choiceIndex)
    : p.value == null || type === 'file'
      ? ''
      : structured
        ? json(p.value)
        : String(p.value),
)
const input = ref<InstanceType<typeof ElInput>>()
const fileLimit = props.limits.maxFileBytes ?? 50000000
const fileName = computed(() => fileInfo(p.value)?.fileName || '未选择文件')
// 保留用户的原始文本和光标位置。只有校验通过才把类型化的值交给草稿。
function update(value: string, field?: HTMLSelectElement) {
  raw.value = value
  const control = field ?? input.value?.input ?? input.value?.textarea
  try {
    const parsed = parseValue(value, p, type)
    control?.setCustomValidity('')
    emit('change', parsed)
  } catch {
    control?.setCustomValidity('请输入合法的 ' + type + ' 值')
  }
}
let reader: FileReader | undefined
onBeforeUnmount(() => {
  reader?.abort()
})
function choose(event: Event) {
  const field = event.target as HTMLInputElement,
    file = field.files?.[0]
  reader?.abort()
  if (!file) {
    field.setCustomValidity('')
    emit('change', null)
    return
  }
  if (file.size > fileLimit) {
    const error = `单文件最多${fileLimit / 1000000}MB，请重新选择`
    field.setCustomValidity(error)
    throw Error(error)
  }
  field.setCustomValidity('正在读取文件，请稍候')
  const current = (reader = new FileReader())
  current.onerror = () => field.setCustomValidity('文件读取失败，请重新选择')
  current.onload = () => {
    if (!field.isConnected || field.files?.[0] !== file || reader !== current) return
    emit('change', {
      fileName: file.name,
      contentType: file.type || 'application/octet-stream',
      base64: String(current.result).split(',')[1],
    })
    field.setCustomValidity('')
  }
  current.readAsDataURL(file)
}
</script>
<template>
  <div :class="{ 'inherited-input': inherited }">
    <p v-if="inherited" :class="environmentChanged ? 'muted' : 'pass'">
      {{
        environmentChanged
          ? '环境已切换，保存时重新检查公共认证，无需复制凭据。'
          : p.name + '：已使用环境公共请求头 ' + inherited + '，无需重复填写。'
      }}
    </p>
    <component :is="inherited ? 'details' : 'div'">
      <summary v-if="inherited">为本计划单独指定值（可选）</summary>
      <label>
        {{ p.name }}
        <select
          v-if="p.choices?.length || type === 'boolean'"
          :data-param="index"
          :disabled="disabled"
          :value="raw"
          @change="update(($event.target as HTMLSelectElement).value, $event.target as HTMLSelectElement)"
        >
          <option value="">待填写</option>
          <template v-if="p.choices?.length">
            <option v-for="(choice, i) in p.choices" :key="i" :value="String(i)">
              {{ typeof choice === 'string' ? choice : json(choice) }}
            </option>
          </template>
          <template v-else>
            <option value="true">是</option>
            <option value="false">否</option>
          </template>
        </select>
        <template v-else-if="type === 'file'">
          <input type="file" :data-param="index" :disabled="disabled" @change="choose" />
          <small>{{ fileName }} · 单文件最多{{ fileLimit / 1000000 }}MB</small>
        </template>
        <el-input
          v-else
          ref="input"
          :type="inputType"
          :model-value="raw"
          :data-param="index"
          :rows="3"
          :placeholder="structured ? (type === 'array' ? '[]' : '{}') : ''"
          :step="numeric ? (type === 'integer' ? '1' : 'any') : undefined"
          :disabled="disabled"
          autocomplete="off"
          @input="update"
        />
        <small class="muted">
          {{ inherited ? '填写后覆盖环境值，留空继续使用公共配置。' : p.description }}
        </small>
      </label>
    </component>
  </div>
</template>
