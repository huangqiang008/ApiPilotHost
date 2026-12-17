<script setup lang="ts">
import { computed } from 'vue'
import { resolveSchema, children, type Field } from '../utils/schema'
import { useWorkbench } from '../stores/workbench'
import { json } from '../utils/display'
const props = defineProps<{ field: Field; depth: number }>(),
  wb = useWorkbench()
const schema = computed(() => resolveSchema(props.field.schema, wb.workspace.schemas))
const fields = computed(() => (props.depth >= 12 ? [] : children(schema.value)))
const type = computed(() => {
  const s = schema.value
  if (!s) return '未声明 Schema'
  return (
    s.type ||
    (s.properties || s.allOf || s.oneOf || s.anyOf
      ? 'object'
      : s.items
        ? 'array'
        : s.$ref
          ? 'object (引用未解析)'
          : 'object (未定义字段)')
  )
})
const example = computed(() => schema.value?.example ?? schema.value?.examples?.[0] ?? schema.value?.default)
const meta = computed(() =>
  [
    schema.value?.format,
    schema.value?.nullable ? '可空' : '',
    schema.value?.enum ? '枚举：' + schema.value.enum.map(json).join(' / ') : '',
  ]
    .filter(Boolean)
    .join(' · '),
)
const description = computed(
  () =>
    props.field.description ||
    schema.value?.description ||
    schema.value?.title ||
    (schema.value?.['x-apiverify-description-reference'] ? '暂无说明' : ''),
)
</script>
<template>
  <li class="schema-node" :class="{ leaf: !fields.length }">
    <component :is="fields.length ? 'details' : 'div'" :open="fields.length && depth < 2 ? true : undefined">
      <component :is="fields.length ? 'summary' : 'span'" class="tree-name">
        <code>{{ field.name }}</code>
        <span class="tree-type">{{ type }}</span>
        <span v-if="field.required" class="tree-required">必填</span>
        <span v-if="meta" class="tree-meta">{{ meta }}</span>
      </component>
      <div v-if="description" class="tree-description">{{ description }}</div>
      <span v-if="depth >= 12" class="tree-unknown">结构较深或存在递归引用，已停止展开</span>
      <span v-else-if="!fields.length && type.startsWith('object')" class="tree-unknown">
        Schema 未定义具体字段
      </span>
      <div v-if="example !== undefined" class="tree-example">
        <span>示例</span>
        <code>{{ typeof example === 'string' ? example : json(example) }}</code>
      </div>
      <ul v-if="fields.length" class="schema-tree">
        <SchemaNode v-for="(child, i) in fields" :key="i" :field="child" :depth="depth + 1" />
      </ul>
    </component>
  </li>
</template>
