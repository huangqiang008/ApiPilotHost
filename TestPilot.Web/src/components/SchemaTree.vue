<script setup lang="ts">
import { computed } from 'vue'
import type { Schema } from '../types'
import { useWorkbench } from '../stores/workbench'
import { resolveSchema, children, type Field } from '../utils/schema'
import SchemaNode from './SchemaNode.vue'
const props = defineProps<{ schema?: Schema; parameters?: Field[]; response?: boolean; required?: boolean }>()
const wb = useWorkbench()
const childrenOfRoot = computed(() => children(resolveSchema(props.schema, wb.workspace.schemas)))
const fields = computed(
  () =>
    props.parameters ??
    (childrenOfRoot.value.length
      ? childrenOfRoot.value
      : [{ name: '值', schema: props.schema, required: props.required }]),
)
const depth = computed(() => Number(!!props.response) + Number(!!childrenOfRoot.value.length))
</script>
<template>
  <div class="schema-table" role="table" :aria-label="response ? '响应字段' : '请求字段'">
    <div class="schema-row schema-labels" role="row">
      <span role="columnheader">字段名</span>
      <span role="columnheader">类型</span>
      <span role="columnheader">{{ response ? '可空' : '必填' }}</span>
      <span role="columnheader">说明</span>
    </div>
    <SchemaNode
      v-for="(field, i) in fields"
      :key="i"
      :field="field"
      :depth="depth"
      :level="0"
      :response="response"
    />
  </div>
</template>
