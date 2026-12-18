<script setup lang="ts">
import { ElButton } from 'element-plus'
import { ArrowDown, ArrowRight } from '@element-plus/icons-vue'
import { computed, ref } from 'vue'
import { resolveSchema, children, type Field } from '../utils/schema'
import { useWorkbench } from '../stores/workbench'
import { json } from '../utils/display'
const props = defineProps<{ field: Field; depth: number; response?: boolean; level: number }>(),
  wb = useWorkbench()
const expanded = ref(props.depth < 2)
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
    !props.response && schema.value?.nullable ? '可空' : '',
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
  <div role="row" class="schema-row">
    <div role="cell" class="field-name" :style="{ paddingInlineStart: Math.min(level, 5) * 8 + 'px' }">
      <el-button
        v-if="fields.length"
        link
        :icon="expanded ? ArrowDown : ArrowRight"
        :aria-expanded="expanded"
        :aria-label="(expanded ? '折叠' : '展开') + field.name"
        @click="expanded = !expanded"
      />
      <code>{{ field.name }}</code>
    </div>
    <div role="cell">
      <code class="tree-type">{{ type }}</code>
      <small v-if="meta" class="muted">{{ meta }}</small>
    </div>
    <div role="cell" v-if="response">
      {{ schema?.nullable == null ? '—' : schema.nullable ? '是' : '否' }}
      <small v-if="field.required" class="tree-required">必填</small>
    </div>
    <div role="cell" v-else :class="{ fail: field.required }">
      {{ field.required == null ? '—' : field.required ? '必填' : '可选' }}
    </div>
    <div role="cell" class="field-description">
      <span v-if="description">{{ description }}</span>
      <span v-if="depth >= 12" class="tree-unknown">结构较深或存在递归引用，已停止展开</span>
      <span v-else-if="!fields.length && type.startsWith('object')" class="tree-unknown">
        Schema 未定义具体字段
      </span>
      <div v-if="example !== undefined" class="tree-example">
        示例
        <code>{{ typeof example === 'string' ? example : json(example) }}</code>
      </div>
    </div>
  </div>
  <template v-if="expanded">
    <SchemaNode
      v-for="(child, i) in fields"
      :key="i"
      :field="child"
      :depth="depth + 1"
      :response="response"
      :level="level + 1"
    />
  </template>
</template>
