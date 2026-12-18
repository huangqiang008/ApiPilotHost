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
  <Batch v-if="wb.planTab?.panel === 'batch'" />
  <Preparation v-else-if="wb.planTab?.panel === 'inputs'" />
  <Generation v-else-if="wb.planTab?.panel === 'generation'" />
  <Generate v-else-if="wb.planTab?.panel === 'generate' || !wb.currentPlan" />
  <PlanEditor v-else :key="wb.currentPlan" :id="wb.currentPlan" />
</template>
