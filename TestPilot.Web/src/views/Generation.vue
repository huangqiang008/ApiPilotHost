<script setup lang="ts">
import Disclosure from '../components/Disclosure.vue'
import { computed } from 'vue'
import { ElButton, ElCard } from 'element-plus'
import { useWorkbench } from '../stores/workbench'
import { modeText, dateText } from '../utils/display'
const wb = useWorkbench()
const g = computed(() => wb.workspace.generations.find((item) => item.id === wb.generationId))
const plans = computed(() => wb.workspace.plans.filter((p) => p.generationId === wb.generationId))
</script>
<template>
  <template v-if="g">
    <div class="section-head">
      <h1>{{ g.goal }}</h1>
      <el-button
        id="delete-generation"
        type="danger"
        plain
        :disabled="wb.deleting"
        @click="
          wb.remove(
            'plans',
            plans.map((p) => p.id),
            [g.id],
          )
        "
      >
        删除本轮生成记录及关联计划
      </el-button>
    </div>
    <p class="muted">{{ modeText(g.mode) }} · {{ dateText(g.createdAt) }} · 本页记录生成依据和范围</p>
    <h3>处理范围与局限</h3>
    <p class="desc">{{ g.summary }}</p>
    <h3>已关联计划（{{ plans.length }}）</h3>
    <p v-for="p in plans" :key="p.id">
      <el-button :data-open-plan="p.id" @click="wb.selectPlan(p.id)">{{ p.name }}</el-button>
    </p>
    <p v-if="!plans.length" class="muted">本轮暂无可执行计划，见下方缺口。</p>
    <h3>未自动覆盖 / 待补测试项（{{ g.gaps.length }}）</h3>
    <el-card shadow="never" v-for="(gap, i) in g.gaps" :key="i" class="card">
      <b>{{ gap.scenario }}</b>
      <p class="desc">
        原因：{{ gap.reason }}
        <br />
        影响：{{ gap.impact }}
      </p>
    </el-card>
    <p v-if="!g.gaps.length" class="muted">本轮未报告缺口，不代表完整需求覆盖或测试已通过。</p>
    <h3>来源依据</h3>
    <Disclosure v-for="s in g.sources" :key="s.id" class="card">
      <template #title>{{ s.id }} · {{ s.location }} · {{ s.version || '版本未记录' }}</template>
      <p class="muted">{{ s.kind }}</p>
      <p class="desc">{{ s.excerpt }}</p>
    </Disclosure>
  </template>
  <p v-else>生成记录不存在，请刷新后重试。</p>
</template>
