<script setup lang="ts">
import { computed } from 'vue'
import type { Schema } from '../types'
import { useWorkbench } from '../stores/workbench'
import { resolveSchema, children } from '../utils/schema'
import SchemaNode from './SchemaNode.vue'
const props = defineProps<{ schema: Schema; depth: number }>(),
  wb = useWorkbench()
const fields = computed(() => children(resolveSchema(props.schema, wb.workspace.schemas)))
</script>
<template>
  <ul class="schema-tree">
    <SchemaNode v-for="(field, i) in fields" :key="i" :field="field" :depth="depth + 1" />
    <SchemaNode v-if="!fields.length" :depth="depth" :field="{ name: '值', schema }" />
  </ul>
</template>
