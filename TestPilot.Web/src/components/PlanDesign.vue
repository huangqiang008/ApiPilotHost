<script setup lang="ts">
import { computed } from 'vue'
import { ElButton, ElTag, ElAlert } from 'element-plus'
import { useWorkbench } from '../stores/workbench'
import { modeText } from '../utils/display'
import type { Plan } from '../types'
const props = defineProps<{ plan: Plan }>(),
  wb = useWorkbench()
const design = computed(() => props.plan.design)
const generation = computed(() => wb.workspace.generations.find((g) => g.id === props.plan.generationId))
const basis: Record<string, string> = {
  requirement: '需求规则',
  design: '设计约束',
  testCase: '已有测试用例',
  contract: '明确接口契约',
  implementation: '当前实现，仅证明流程、契约和一致性，不证明业务规则正确',
}
</script>
<template>
  <section v-if="design" id="plan-design" class="card plan-design">
    <h2 class="card-heading">
      测试场景与依据
      <el-tag>{{ modeText(generation?.mode) }}</el-tag>
    </h2>
    <template
      v-for="(text, title) in {
        场景: design.scenario,
        前置条件: design.preconditions,
        关键业务操作: design.operations,
        预期结果: design.expectedResult,
      }"
      :key="title"
    >
      <h4>{{ title }}</h4>
      <p class="desc">{{ text }}</p>
    </template>
    <el-alert
      :type="design.basis === 'implementation' ? 'warning' : 'info'"
      :closable="false"
      :title="'预期依据：' + (basis[design.basis] || design.basis)"
    />
    <el-alert
      v-if="design.pendingConfirmations.length"
      type="info"
      :closable="false"
      title="计划记录的确认事项，当前状态见执行前检查"
      :description="design.pendingConfirmations.join('\n')"
    />
    <el-button v-if="generation" id="view-generation" @click="wb.selectGeneration(generation.id)">
      查看生成来源及未覆盖项
    </el-button>
    <p class="muted">需调整场景或预期时，将修改要求交给智能体维护此计划。</p>
  </section>
</template>
