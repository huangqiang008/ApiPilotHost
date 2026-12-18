<script setup lang="ts">
import { useWorkbench } from '../stores/workbench'
import { ElEmpty } from 'element-plus'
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
  <Generate v-else-if="wb.planTab?.panel === 'generate' || (!wb.currentPlan && !wb.project?.planCount)" />
  <el-empty v-else-if="!wb.currentPlan" description="展开分类，选择一条 AI 计划查看详情" />
  <PlanEditor v-else :key="wb.currentPlan" :id="wb.currentPlan" />
</template>
