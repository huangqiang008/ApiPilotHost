<script setup lang="ts">
import type { Origin } from '../types/results'
defineProps<{ origins?: Origin[]; parameters?: string[]; linkSteps?: boolean }>()
const emit = defineEmits<{ locate: [origin: Origin] }>()
</script>

<template>
  <details v-if="origins?.length" class="origins">
    <summary>参数来源与执行身份 · {{ origins.length }}</summary>
    <small v-for="(o, i) in origins" :key="i">
      {{ o.rowId ? o.rowId + ' / ' : '' }}{{ o.stepId }} · {{ o.location }} ·
      <b>{{ o.name }}</b>
      ← {{ o.source }} {{ o.sourceStep }} {{ o.path }} · {{ o.state }}
      <button v-if="linkSteps && o.sourceStep" type="button" @click="emit('locate', o)">查看上游</button>
      <button v-else-if="parameters?.includes(o.name) && !o.sourceStep" type="button" @click="emit('locate', o)">
        定位参数
      </button>
    </small>
  </details>
</template>

<style scoped>
.origins {
  margin: 12px 0;
  overflow-wrap: anywhere;
}
summary {
  cursor: pointer;
}
button {
  background: transparent;
  color: var(--el-color-primary);
  cursor: pointer;
  border: none;
}
small {
  display: block;
  margin: 6px 0;
}
</style>
