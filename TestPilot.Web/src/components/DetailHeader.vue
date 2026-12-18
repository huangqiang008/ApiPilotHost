<script setup lang="ts">
import MoreAction from './MoreAction.vue'
defineProps<{ title: string; deleteId: string; deleteLabel: string; disabled: boolean }>()
defineEmits<{ remove: [] }>()
</script>

<template>
  <header class="detail-header workspace-bar">
    <div class="section-head bar-title">
      <h1 :title="title">{{ title }}</h1>
      <slot name="status" />
      <div class="detail-actions">
        <slot name="actions" />
        <MoreAction :id="deleteId" :label="deleteLabel" :disabled="disabled" @select="$emit('remove')" />
      </div>
    </div>
    <slot />
  </header>
</template>
