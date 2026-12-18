<script setup lang="ts">
import Disclosure from './Disclosure.vue'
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
  <Disclosure v-if="design" id="plan-design" class="card plan-design">
    <template #title>
      测试场景与依据
      <el-tag>{{ modeText(generation?.mode) }}</el-tag>
      <span class="muted collapse-hint">（点击展开）</span>
    </template>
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
      type="warning"
      :closable="false"
      title="以下业务规则待确认，暂不能执行"
      :description="design.pendingConfirmations.join('\n')"
    />
    <el-button v-if="generation" id="view-generation" @click="wb.selectGeneration(generation.id)">
      查看生成来源及未覆盖项
    </el-button>
    <p class="muted">需调整场景或预期时，将修改要求交给智能体维护此计划。</p>
  </Disclosure>
</template>
