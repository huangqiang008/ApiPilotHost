<script setup lang="ts">
import { ElButton, ElCheckbox, ElCheckboxGroup } from 'element-plus'
import { ref, computed, watch } from 'vue'
import { useWorkbench } from '../stores/workbench'
import { apiGroup, dateText, runStatus, statusText, category } from '../utils/display'
import type { Kind } from '../types'
const wb = useWorkbench(),
  kind = wb.view as Kind
const text = {
  apis: [
    '清理接口',
    '按左侧搜索筛选接口，再勾选删除。已保存计划的接口快照和执行报告会保留。重新扫描会导入源码中仍存在的接口。',
    '清空全部接口',
  ],
  plans: [
    '清理 AI 计划',
    '按左侧搜索筛选计划，再勾选删除。历史执行报告会保留，无关联计划的生成记录可单独勾选删除。',
    '清空全部计划及生成记录',
  ],
  runs: [
    '清理执行记录',
    '按左侧搜索、结果和时间筛选记录，再勾选删除。正在执行的任务需先停止或等待完成。',
    '清空全部执行记录',
  ],
}[kind]
const items = computed(() =>
  kind === 'apis'
    ? wb.apis.map((a) => ({ id: a.id, name: a.name, detail: a.method + ' ' + a.path + ' · ' + apiGroup(a) }))
    : kind === 'plans'
      ? wb.plans.map((p) => ({
          id: p.id,
          name: p.name,
          detail: category(p) + ' · ' + p.steps.length + ' 步',
        }))
      : wb.runs.map((r) => ({
          id: r.id,
          name: r.planName,
          detail: wb.runCategory(r) + ' · ' + statusText(runStatus(r)) + ' · ' + dateText(r.startedAt),
        })),
)
// 关联关系以完整工作区为准，过滤掉的计划也会占用其来源记录。
const orphans = computed(() =>
  kind === 'plans'
    ? wb.generations.filter((g) => !wb.workspace.plans.some((p) => p.generationId === g.id))
    : [],
)
const selected = ref<string[]>([]),
  generations = ref<string[]>([])
const count = computed(() => selected.value.length + generations.value.length)
function select(all: boolean) {
  selected.value = all ? items.value.map((i) => i.id) : []
  generations.value = all ? orphans.value.map((g) => g.id) : []
}
watch([items, orphans], () => select(false))
</script>
<template>
  <div class="section-head">
    <h1>{{ text[0] }}</h1>
    <el-button id="close-cleanup" @click="wb.show()">返回</el-button>
  </div>
  <p class="desc">{{ text[1] }}</p>
  <div class="cleanup-toolbar">
    <el-button id="select-cleanup" @click="select(true)">全选当前列表</el-button>
    <el-button id="clear-cleanup" @click="select(false)">取消选择</el-button>
    <span id="cleanup-count" class="muted">已选 {{ count }} 条</span>
    <el-button
      id="delete-cleanup"
      type="danger"
      plain
      :disabled="!count || wb.deleting"
      @click="wb.remove(kind, selected, generations)"
    >
      删除所选
    </el-button>
    <el-button
      id="delete-all-cleanup"
      type="danger"
      plain
      :disabled="wb.deleting"
      @click="wb.remove(kind, [], [], true)"
    >
      {{ text[2] }}
    </el-button>
  </div>
  <div class="cleanup-list">
    <el-checkbox-group v-model="selected">
      <el-checkbox
        v-for="item in items"
        :key="item.id"
        class="cleanup-item"
        :data-cleanup-id="item.id"
        :value="item.id"
      >
        <span>
          <b>{{ item.name }}</b>
          <small>{{ item.detail }}</small>
        </span>
      </el-checkbox>
    </el-checkbox-group>
    <p v-if="!items.length" class="muted">当前列表没有可删除的条目。</p>
    <h3 v-if="orphans.length">无关联计划的生成记录</h3>
    <el-checkbox-group v-model="generations">
      <el-checkbox
        v-for="g in orphans"
        :key="g.id"
        class="cleanup-item"
        :data-cleanup-generation="g.id"
        :value="g.id"
      >
        <span>
          <b>{{ g.goal }}</b>
          <small>{{ dateText(g.createdAt) }} · {{ g.gaps.length }} 项待补</small>
        </span>
      </el-checkbox>
    </el-checkbox-group>
  </div>
</template>
