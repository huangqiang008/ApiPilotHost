<script setup lang="ts">
import { ElCollapse, ElCollapseItem } from 'element-plus'
import { computed, ref, watch } from 'vue'

const props = defineProps<{ plain?: boolean; open?: boolean; fixed?: boolean; reveal?: number }>()
const emit = defineEmits<{ toggle: [open: boolean] }>()
const expanded = ref(!!props.open)
watch(
  () => props.open,
  (open) => (expanded.value = !!open),
)
watch(
  () => props.reveal,
  (count) => {
    if (count) expanded.value = true
  },
)
const active = computed({
  get: () => (expanded.value ? ['content'] : []),
  set: (names: string[]) => {
    expanded.value = names.length > 0
    emit('toggle', expanded.value)
  },
})
</script>

<template>
  <div v-if="plain">
    <slot name="title" />
    <slot />
  </div>
  <el-collapse v-else v-model="active" class="disclosure" :before-collapse="() => !fixed">
    <el-collapse-item name="content">
      <template #title><slot name="title" /></template>
      <slot />
    </el-collapse-item>
  </el-collapse>
</template>
