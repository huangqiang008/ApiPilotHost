<script setup lang="ts">
import Disclosure from './Disclosure.vue'
import { computed, ref, onBeforeUnmount } from 'vue'
import {
  ElInput,
  ElSelect,
  ElOption,
  ElFormItem,
  ElButton,
  ElUpload,
  type UploadFile,
  type UploadInstance,
} from 'element-plus'
import { useWorkbench } from '../stores/workbench'
import { fileInfo, parameterType, parseValue } from '../utils/parameters'
import { json } from '../utils/display'
import type { Limits, Parameter, ParameterSource } from '../types'
const props = defineProps<{
  parameter: Parameter
  sources?: ParameterSource[]
  index: number
  fieldPath: string
  fieldLabel?: string
  placeholder?: string
  limits: Limits
  inherited?: string
  environmentId?: string
  environmentChanged?: boolean
  disabled: boolean
}>()
const emit = defineEmits<{ change: [value: unknown] }>()
const workspace = useWorkbench().workspace
const p = props.parameter,
  type = parameterType(p, props.sources, workspace)
const generated = computed(() =>
  workspace.environments
    .find((e) => e.id === props.environmentId)
    ?.signing?.headerNames.some((h) => h.toLowerCase() === props.inherited?.toLowerCase()),
)
const structured = type === 'array' || type === 'object'
const numeric = type === 'integer' || type === 'number'
const inputType = structured
  ? 'textarea'
  : numeric
    ? 'text'
    : /token|password|secret|authorization|cookie|api[-_]?key/i.test(p.name)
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
const error = ref('')
const upload = ref<UploadInstance>()
const expanded = ref(false)
function validate(_rule: unknown, _value: unknown, done: (error?: Error) => void) {
  if (!props.disabled && error.value) {
    expanded.value = true
    done(new Error(error.value))
  } else done()
}
const fileLimit = props.limits.maxFileBytes ?? 50000000
const fileName = computed(() => fileInfo(p.value)?.fileName || '未选择文件')
// 保留用户的原始文本和光标位置。只有校验通过才把类型化的值交给草稿。
function update(value: string) {
  raw.value = value
  try {
    const parsed = parseValue(value, p, type)
    error.value = ''
    emit('change', parsed)
  } catch {
    error.value = '请输入合法的 ' + type + ' 值'
  }
}
let reader: FileReader | undefined
onBeforeUnmount(() => {
  reader?.abort()
})
function clearFile() {
  reader?.abort()
  reader = undefined
  error.value = ''
  emit('change', null)
}
function choose(selected: UploadFile) {
  const file = selected.raw
  upload.value?.clearFiles()
  if (!file) return
  reader?.abort()
  if (file.size > fileLimit) {
    error.value = `单文件最多${fileLimit / 1000000}MB，请重新选择`
    return
  }
  error.value = '正在读取文件，请稍候'
  const current = (reader = new FileReader())
  current.onerror = () => (error.value = '文件读取失败，请重新选择')
  current.onload = () => {
    if (reader !== current) return
    emit('change', {
      fileName: file.name,
      contentType: file.type || 'application/octet-stream',
      base64: String(current.result).split(',')[1],
    })
    error.value = ''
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
          : generated
            ? p.name + '：由签名脚本自动生成 ' + inherited + '，无需填写。'
            : p.name + '：已使用环境公共请求头 ' + inherited + '，无需重复填写。'
      }}
    </p>
    <Disclosure
      v-if="!inherited || !generated || environmentChanged"
      :plain="!inherited"
      :open="expanded"
      @toggle="expanded = $event"
    >
      <template v-if="inherited" #title>为本计划单独指定值（可选）</template>
      <el-form-item
        class="parameter-field"
        :prop="fieldPath"
        :label="fieldLabel ?? p.name"
        :error="error"
        :rules="{ validator: validate }"
      >
        <el-select
          v-if="p.choices?.length || type === 'boolean'"
          :data-param="index"
          :disabled="disabled"
          :model-value="raw"
          :empty-values="[null, undefined]"
          @change="update"
        >
          <el-option value="" label="待填写" />
          <template v-if="p.choices?.length">
            <el-option
              v-for="(choice, i) in p.choices"
              :key="i"
              :value="String(i)"
              :label="typeof choice === 'string' ? choice : json(choice)"
            />
          </template>
          <template v-else>
            <el-option value="true" label="是" />
            <el-option value="false" label="否" />
          </template>
        </el-select>
        <template v-else-if="type === 'file'">
          <el-upload
            ref="upload"
            :auto-upload="false"
            :show-file-list="false"
            :disabled="disabled"
            :data-param="index"
            :on-change="choose"
          >
            <el-button :disabled="disabled">选择文件</el-button>
          </el-upload>
          <el-button v-if="fileInfo(p.value) || error" link :disabled="disabled" @click="clearFile">
            清空文件
          </el-button>
          <small>{{ fileName }} · 单文件最多{{ fileLimit / 1000000 }}MB</small>
        </template>
        <el-input
          v-else
          :validate-event="false"
          :type="inputType"
          :model-value="raw"
          :data-param="index"
          :rows="3"
          :placeholder="placeholder || (structured ? (type === 'array' ? '[]' : '{}') : '')"
          :inputmode="numeric ? 'decimal' : undefined"
          :disabled="disabled"
          autocomplete="off"
          @input="update"
        />
        <small class="muted">
          {{ inherited ? '填写后覆盖环境值，留空继续使用公共配置。' : p.description }}
        </small>
      </el-form-item>
    </Disclosure>
  </div>
</template>
