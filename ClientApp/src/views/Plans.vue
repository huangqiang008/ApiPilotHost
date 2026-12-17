<script setup lang="ts">
import { useWorkbench } from '../stores/workbench'
import Generate from './Generate.vue'
import Generation from './Generation.vue'
import PlanEditor from './PlanEditor.vue'
import Preparation from './Preparation.vue'
import Batch from './Batch.vue'
const wb = useWorkbench()
</script>
<template>
  <Batch v-if="wb.panel === 'batch'" />
  <Preparation v-else-if="wb.panel === 'inputs'" />
  <Generation v-else-if="wb.panel === 'generation'" />
  <Generate v-else-if="wb.panel === 'generate' || !wb.currentPlan" />
  <PlanEditor v-else :key="wb.currentPlan" :id="wb.currentPlan" />
</template>
