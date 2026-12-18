<script setup lang="ts">
import { ElButton, ElInput, ElSelect, ElOption, ElFormItem, ElForm, ElPopover } from 'element-plus'
import {
  ArrowDownBold,
  ArrowUpBold,
  Clock,
  Filter,
  Plus,
  Search,
  Setting,
  VideoPlay,
} from '@element-plus/icons-vue'
import MoreAction from '../components/MoreAction.vue'
import { computed, reactive, ref, shallowRef, watch } from 'vue'
import { useWorkbench } from '../stores/workbench'
import { modeText } from '../utils/display'
import { directory, type Group } from '../api/directory'
import DirectoryGroup from '../components/DirectoryGroup.vue'
import { showError } from '../composables/useNotifications'
const wb = useWorkbench()
const titles = {
  apis: '接口目录',
  plans: '计划目录',
  runs: '执行记录',
  settings: '设置',
  overview: '项目总览',
  mcp: 'MCP连接',
}
const filter = computed(() =>
  wb.view === 'apis' || wb.view === 'plans' || wb.view === 'runs' ? wb.directoryFilter(wb.view) : undefined,
)
const list = ref<HTMLElement>()
defineExpose({ list })
const historyOpen = ref(false)
function openGeneration(id: string) {
  historyOpen.value = false
  wb.selectGeneration(id)
}
const filtered = computed(() => wb.runFilter.time !== 'all' || wb.runFilter.status !== 'all')
const total = computed(() => {
  if (wb.view === 'apis') return wb.project?.apiCount ?? 0
  if (wb.view === 'plans') return wb.project?.planCount ?? 0
  return wb.project?.runCount ?? 0
})
const groups = shallowRef<Group[]>([])
const matched = computed(() => groups.value.reduce((n, g) => n + g.total, 0))
const failures = computed(() => groups.value.reduce((n, g) => n + g.failed, 0))
const busy = ref(false),
  failed = ref(false),
  retry = ref(0)
watch(
  [filter, retry],
  ([value], _, cleanup) => {
    groups.value = []
    if (value?.kind === 'runs') wb.runMatches = undefined
    failed.value = false
    busy.value = !!value
    if (!value) return
    let stale = false
    const timer = setTimeout(
      async () => {
        try {
          const response = await directory(value, 'groups')
          if (!stale) {
            groups.value = response.groups
            if (value.kind === 'runs') wb.runMatches = response.total
          }
        } catch (e) {
          if (!stale) {
            failed.value = true
            showError(e)
          }
        } finally {
          if (!stale) busy.value = false
        }
      },
      value.search ? 220 : 0,
    )
    cleanup(() => {
      stale = true
      clearTimeout(timer)
    })
  },
  { immediate: true },
)
// 记住各项目的展开状态，搜索期间临时展开，不覆盖原选择。
const opened = reactive(new Set<string>())
const key = (name: string) => JSON.stringify([wb.workspace.projectId, wb.view, name])
function toggle(name: string, on = !opened.has(key(name))) {
  if (on) opened.add(key(name))
  else opened.delete(key(name))
}
function expand(on: boolean) {
  for (const group of groups.value) toggle(group.name, on)
}
</script>
<template>
  <aside>
    <div class="workspace-bar directory-header">
      <div class="bar-title">
        <strong id="sidebar-title">{{ titles[wb.view] }}</strong>
        <span class="directory-count" :title="matched + ' / ' + total">
          <template v-if="!busy && !failed && matched !== total">{{ matched }}/</template>
          {{ total }}
        </span>
        <div id="group-controls" class="group-controls" role="group" aria-label="目录操作">
          <el-button
            v-if="wb.view === 'plans'"
            id="prepare-generation"
            type="primary"
            link
            :icon="Plus"
            aria-label="准备生成计划"
            title="准备生成计划"
            @click="wb.show('generate')"
          >
            生成
          </el-button>
          <el-button
            id="expand-groups"
            class="bar-icon"
            text
            :icon="ArrowDownBold"
            title="全部展开"
            aria-label="全部展开"
            :disabled="busy || !!filter?.search"
            @click="expand(true)"
          />
          <el-button
            id="collapse-groups"
            class="bar-icon"
            text
            :icon="ArrowUpBold"
            title="全部折叠"
            aria-label="全部折叠"
            :disabled="busy || !!filter?.search"
            @click="expand(false)"
          />
          <MoreAction
            :key="wb.view"
            directory
            :id="'cleanup-' + wb.view"
            :label="'清理' + (wb.view === 'apis' ? '接口' : wb.view === 'plans' ? '计划' : '执行记录')"
            @select="wb.show('cleanup')"
          />
        </div>
      </div>
      <div class="directory-search">
        <el-input
          class="sidebar-search"
          clearable
          id="search"
          :prefix-icon="Search"
          :disabled="wb.loading"
          v-model="wb.search"
          aria-label="搜索目录"
          :placeholder="wb.view === 'apis' ? '搜索接口名称或路径' : '搜索计划名称或分类'"
          autocomplete="off"
        />
        <el-popover v-if="wb.view === 'runs'" trigger="click" placement="bottom-end" :width="210">
          <template #reference>
            <el-button id="toggle-run-filters" :type="filtered ? 'primary' : 'default'" plain :icon="Filter">
              {{ filtered ? '已筛选' : '筛选' }}
            </el-button>
          </template>
          <el-form label-position="top" :model="wb.runFilter" @submit.prevent id="run-filters">
            <el-form-item label="结果">
              <el-select
                id="run-status-filter"
                size="small"
                :teleported="false"
                v-model="wb.runFilter.status"
              >
                <el-option value="all" label="全部结果" />
                <el-option value="failed" label="失败" />
                <el-option value="passed" label="通过" />
                <el-option value="cancelled" label="已取消" />
              </el-select>
            </el-form-item>
            <el-form-item label="时间">
              <el-select id="run-time-filter" size="small" :teleported="false" v-model="wb.runFilter.time">
                <el-option value="all" label="全部时间" />
                <el-option value="1" label="今天" />
                <el-option value="7" label="最近7天" />
                <el-option value="30" label="最近30天" />
              </el-select>
            </el-form-item>
            <el-button
              link
              type="primary"
              @click="Object.assign(wb.runFilter, { status: 'all', time: 'all' })"
            >
              重置筛选
            </el-button>
          </el-form>
        </el-popover>
      </div>
    </div>
    <div id="sidebar" ref="list">
      <template v-if="filter">
        <p v-if="busy" class="muted">正在读取分类…</p>
        <el-button v-else-if="failed" link type="primary" @click="retry++">重新读取分类</el-button>
        <p v-else-if="!groups.length" class="muted">
          {{
            filter.kind === 'apis'
              ? filter.search
                ? '没有匹配的接口。'
                : '让智能体通过MCP扫描接口。'
              : filter.kind === 'plans'
                ? filter.search
                  ? '没有匹配的计划。'
                  : '告诉智能体测试目标，由其生成并保存计划。'
                : wb.project?.runCount
                  ? '没有符合搜索或筛选条件的执行记录。'
                  : '执行后在这里查看报告。'
          }}
        </p>
        <DirectoryGroup
          v-for="group in groups"
          :key="key(group.name)"
          :group="group"
          :filter="filter"
          :class="
            filter.kind === 'apis'
              ? 'api-controller-group'
              : filter.kind === 'plans'
                ? 'plan-category-group'
                : 'run-category-group'
          "
          :data-category-key="filter.kind === 'plans' ? key(group.name) : undefined"
          :data-group-key="filter.kind !== 'plans' ? key(group.name) : undefined"
          :open="!!filter.search || opened.has(key(group.name))"
          @toggle="toggle(group.name, $event)"
        />
      </template>
    </div>
    <div
      v-if="wb.view === 'plans'"
      id="plan-actions"
      class="sidebar-footer plan-actions"
      role="group"
      aria-label="计划操作"
    >
      <el-popover v-model:visible="historyOpen" trigger="click" placement="top-start" :width="280">
        <template #reference>
          <el-button id="generation-history" text :icon="Clock">
            生成记录与待补项（{{ wb.generations.length }}）
          </el-button>
        </template>
        <div class="generation-list">
          <span v-if="!wb.generations.length" class="muted">没有匹配的生成记录。</span>
          <el-button
            v-for="g in wb.generations"
            :key="g.id"
            class="list-item"
            :data-generation="g.id"
            :title="g.goal"
            @click="openGeneration(g.id)"
          >
            {{ g.goal }}
            <small>{{ modeText(g.mode) }} · {{ g.gaps.length }} 项缺口</small>
          </el-button>
        </div>
      </el-popover>
      <el-button id="prepare-inputs" :icon="Setting" @click="wb.show('inputs')">集中准备输入</el-button>
      <el-button id="prepare-batch" :icon="VideoPlay" @click="wb.batch()">批量执行</el-button>
    </div>
    <div v-if="wb.view === 'runs'" id="counts" class="sidebar-footer">
      {{ matched }} / {{ total }} 次执行 ·
      <span :class="{ fail: failures }">{{ failures }} 次失败</span>
    </div>
  </aside>
</template>
