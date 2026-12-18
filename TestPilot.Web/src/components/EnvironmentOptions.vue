<script setup lang="ts">
import { ElOption } from 'element-plus'
import type { EnvironmentOption } from '../types'
defineProps<{ items: Pick<EnvironmentOption, 'id' | 'name' | 'baseUrl'>[] }>()
</script>
<template>
  <el-option v-for="env in items" :key="env.id" :value="env.id" :label="env.name + ' · ' + env.baseUrl" />
</template>
