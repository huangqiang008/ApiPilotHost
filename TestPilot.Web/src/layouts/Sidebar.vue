<script setup lang="ts">
import Disclosure from '../components/Disclosure.vue'
import { ElButton, ElInput, ElSelect, ElOption, ElFormItem, ElForm, ElTooltip } from 'element-plus'
import { computed, reactive } from 'vue'
import { useWorkbench } from '../stores/workbench'
import {
  groupBy,
  apiGroup,
  category,
  runStatus,
  tone,
  modeText,
  unsupported,
  isFailed,
  statusText,
  dateText,
} from '../utils/display'
const wb = useWorkbench()
const titles = {
  apis: '接口目录',
  plans: 'AI计划',
  runs: '执行记录',
  settings: '设置',
  overview: '项目总览',
  mcp: 'MCP连接',
}
const apis = computed(() => groupBy(wb.apis, apiGroup)),
  plans = computed(() => groupBy(wb.plans, category)),
  runs = computed(() => groupBy(wb.runs, wb.runCategory))
// 记住各项目的展开状态，搜索期间临时展开，不覆盖原选择。
const opened = reactive(new Set<string>())
const key = (name: string) => JSON.stringify([wb.workspace.projectId, wb.view, name])
function toggle(name: string, on = !opened.has(key(name))) {
  if (on) opened.add(key(name))
  else opened.delete(key(name))
}
function expand(on: boolean) {
  const names =
    wb.view === 'plans'
      ? wb.workspace.plans.map(category)
      : wb.view === 'apis'
        ? wb.workspace.apis.map(apiGroup)
        : wb.records.map(wb.runCategory)
  for (const name of names) toggle(name, on)
}
</script>
<template>
  <aside>
    <div id="sidebar-title">{{ titles[wb.view] }}</div>
    <el-input
      class="sidebar-search"
      clearable
      id="search"
      :disabled="wb.loading"
      v-model="wb.search"
      placeholder="搜索…"
      autocomplete="off"
    />
    <div id="plan-actions" class="plan-actions" role="group" aria-label="计划操作">
      <template v-if="wb.view === 'plans'">
        <el-button id="prepare-generation" type="primary" @click="wb.show('generate')">
          准备生成计划
        </el-button>
        <el-button id="prepare-inputs" @click="wb.show('inputs')">集中准备输入</el-button>
        <el-button id="prepare-batch" @click="wb.batch()">批量执行</el-button>
      </template>
      <el-button :id="'cleanup-' + wb.view" @click="wb.show('cleanup')">
        清理{{ wb.view === 'apis' ? '接口' : wb.view === 'plans' ? '计划' : '执行记录' }}
      </el-button>
    </div>
    <div id="group-controls" class="group-controls" role="group" aria-label="分组显示">
      <span>分组</span>
      <div>
        <el-button id="expand-groups" @click="expand(true)">全部展开</el-button>
        <el-button id="collapse-groups" @click="expand(false)">全部折叠</el-button>
      </div>
    </div>
    <el-form
      label-position="top"
      :model="wb.runFilter"
      @submit.prevent
      id="run-filters"
      class="run-filters"
      :hidden="wb.view !== 'runs'"
    >
      <el-form-item label="结果">
        <el-select id="run-status-filter" size="small" v-model="wb.runFilter.status">
          <el-option value="all" label="全部结果" />
          <el-option value="failed" label="失败" />
          <el-option value="passed" label="通过" />
          <el-option value="cancelled" label="已取消" />
        </el-select>
      </el-form-item>
      <el-form-item label="时间">
        <el-select id="run-time-filter" size="small" v-model="wb.runFilter.time">
          <el-option value="all" label="全部时间" />
          <el-option value="1" label="今天" />
          <el-option value="7" label="最近7天" />
          <el-option value="30" label="最近30天" />
        </el-select>
      </el-form-item>
    </el-form>
    <div id="sidebar">
      <template v-if="wb.view === 'apis'">
        <Disclosure
          v-for="[name, items] in apis"
          :key="key(name)"
          class="api-controller-group"
          :data-group-key="key(name)"
          :open="!!wb.search || opened.has(key(name))"
          :fixed="!!wb.search"
          @toggle="toggle(name, $event)"
        >
          <template #title>{{ name }} ({{ items.length }})</template>
          <el-tooltip
            v-for="a in items"
            :key="a.id"
            :content="a.name"
            placement="right"
            :show-after="650"
            popper-class="directory-tip"
          >
            <el-button
              class="api-item"
              :class="{ selected: a.id === wb.api?.id }"
              :data-api="a.id"
              @click="wb.selectApi(a.id)"
            >
              <span class="method" :class="a.method.toLowerCase()">{{ a.method }}</span>
              {{ a.name }}
            </el-button>
          </el-tooltip>
        </Disclosure>
        <p v-if="!apis.length" class="muted">
          {{ wb.search ? '没有匹配的接口。' : '让智能体通过MCP扫描接口。' }}
        </p>
      </template>
      <template v-else-if="wb.view === 'plans'">
        <Disclosure
          v-for="[name, items] in plans"
          :key="key(name)"
          class="plan-category-group"
          :data-category-key="key(name)"
          :open="!!wb.search || opened.has(key(name))"
          :fixed="!!wb.search"
          @toggle="toggle(name, $event)"
        >
          <template #title>
            <span>{{ name }}</span>
            <small>{{ items.length }} 条</small>
          </template>
          <el-tooltip
            v-for="p in items"
            :key="p.id"
            :content="p.name"
            placement="right"
            :show-after="650"
            popper-class="directory-tip"
          >
            <el-button
              class="list-item"
              :class="{ selected: p.id === wb.currentPlan && wb.panel === 'detail' }"
              :data-plan="p.id"
              @click="wb.selectPlan(p.id)"
            >
              {{ p.name }}
              <small>{{ p.steps.length }} 步{{ unsupported(p) ? ' · 待整理' : '' }}</small>
            </el-button>
          </el-tooltip>
        </Disclosure>
        <p v-if="!plans.length" class="muted">
          {{ wb.search ? '没有匹配的计划。' : '告诉智能体测试目标，由其生成并保存计划。' }}
        </p>
        <h3>生成记录与待补项</h3>
        <el-button
          v-for="g in wb.generations"
          :key="g.id"
          class="list-item"
          :data-generation="g.id"
          @click="wb.selectGeneration(g.id)"
        >
          {{ g.goal }}
          <small>{{ modeText(g.mode) }} · {{ g.gaps.length }} 项缺口</small>
        </el-button>
      </template>
      <template v-else-if="wb.view === 'runs'">
        <Disclosure
          v-for="[name, items] in runs"
          :key="key(name)"
          class="run-category-group"
          :data-group-key="key(name)"
          :open="!!wb.search || opened.has(key(name))"
          :fixed="!!wb.search"
          @toggle="toggle(name, $event)"
        >
          <template #title>
            <span>{{ name }}</span>
            <small>{{ items.length }} 次 · {{ items.filter(isFailed).length }} 失败</small>
          </template>
          <el-tooltip
            v-for="r in items"
            :key="r.id"
            :content="r.planName"
            placement="right"
            :show-after="650"
            popper-class="directory-tip"
          >
            <el-button
              class="list-item"
              :class="{ selected: r.id === wb.run?.id }"
              :data-run="r.id"
              @click="wb.selectRun(r.id)"
            >
              <span :class="tone(runStatus(r))">
                {{ runStatus(r) === 'passed' ? '✓' : isFailed(r) ? '×' : '–' }}
              </span>
              {{ r.planName }}
              <small>
                {{ dateText(r.startedAt) }} · {{ statusText(runStatus(r)) }} ·
                {{ (r.elapsedMs / 1000).toFixed(1) }}秒
              </small>
            </el-button>
          </el-tooltip>
        </Disclosure>
        <p v-if="!runs.length" class="muted">
          {{ wb.workspace.runs.length ? '没有符合搜索或筛选条件的执行记录。' : '执行后在这里查看报告。' }}
        </p>
      </template>
    </div>
    <div id="counts" class="sidebar-footer">
      <template v-if="wb.view === 'runs'">
        {{ wb.runs.length }} / {{ wb.records.length }} 次执行 · {{ wb.runs.filter(isFailed).length }} 次失败
      </template>
      <template v-else>
        {{ wb.workspace.apis.length }} 个接口 · {{ wb.workspace.plans.length }} 条计划
      </template>
    </div>
  </aside>
</template>
