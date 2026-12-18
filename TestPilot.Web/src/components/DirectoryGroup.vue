<script setup lang="ts">
import { ref, watch } from 'vue'
import { Folder, Document } from '@element-plus/icons-vue'
import { ElButton, ElTooltip, ElIcon } from 'element-plus'
import Disclosure from './Disclosure.vue'
import type { DirectoryFilter, Group } from '../api/directory'
import { useDirectoryPage } from '../composables/useDirectoryPage'
import { useWorkbench } from '../stores/workbench'
import { tone, dateText, statusText } from '../utils/display'

const props = defineProps<{ group: Group; filter: DirectoryFilter; open: boolean }>()
defineEmits<{ toggle: [value: boolean] }>()
const wb = useWorkbench()
const { items, total, started, busy, failed, more } = useDirectoryPage(
  () => ({ ...props.filter, category: props.group.name }),
  true,
)
const placeholder = ref<HTMLElement>()
// 折叠时保留已加载页。全部展开只观察各组入口，滚动进入可视区域后才读首页。
watch(
  placeholder,
  (element, _, cleanup) => {
    if (!element) return
    const observer = new IntersectionObserver((entries) => {
      if (entries.some((entry) => entry.isIntersecting) && props.open && !started.value) void more()
    })
    observer.observe(element)
    cleanup(() => observer.disconnect())
  },
  { flush: 'post' },
)
</script>
<template>
  <Disclosure :open="open" :fixed="!!filter.search" @toggle="$emit('toggle', $event)">
    <template #title>
      <el-icon><Folder /></el-icon>
      <span v-if="filter.kind === 'apis'">
        {{ group.name }}
        <small>({{ group.total }})</small>
      </span>
      <template v-else>
        <span>{{ group.name }}</span>
        <small v-if="filter.kind === 'plans'">{{ group.total }} 条</small>
        <small v-else>{{ group.total }} 次 · {{ group.failed }} 失败</small>
      </template>
    </template>
    <template v-if="open">
      <div v-if="!started" ref="placeholder" class="muted">正在读取…</div>
      <el-tooltip
        v-for="item in items"
        :key="item.id"
        :content="item.name"
        placement="right"
        :show-after="650"
        popper-class="directory-tip"
      >
        <el-button
          v-if="filter.kind === 'apis'"
          class="api-item"
          :class="{ selected: item.id === wb.apiId && wb.panel === 'detail' }"
          :data-api="item.id"
          @click="wb.selectApi(item.id)"
        >
          <span class="method" :class="item.method?.toLowerCase()">{{ item.method }}</span>
          <span class="entry-name">{{ item.name }}</span>
        </el-button>
        <el-button
          v-else-if="filter.kind === 'plans'"
          class="list-item"
          :class="{ selected: item.id === wb.currentPlan && wb.panel === 'detail' }"
          :data-plan="item.id"
          @click="wb.selectPlan(item.id)"
        >
          <el-icon><Document /></el-icon>
          <span class="entry-name">{{ item.name }}</span>
          <small>{{ item.stepCount }} 步{{ item.unsupported ? ' · 待整理' : '' }}</small>
        </el-button>
        <el-button
          v-else
          class="list-item"
          :class="{ selected: item.id === wb.runId && wb.panel === 'detail' }"
          :data-run="item.id"
          @click="wb.selectRun(item.id)"
        >
          <span :class="tone(item.status)">
            {{ item.status === 'passed' ? '✓' : item.status === 'failed' ? '×' : '–' }}
          </span>
          <span class="entry-name">{{ item.name }}</span>
          <small>
            {{ dateText(item.startedAt) }} · {{ statusText(item.status) }} ·
            {{ (item.elapsedMs / 1000).toFixed(1) }}秒
          </small>
        </el-button>
      </el-tooltip>
      <el-button
        v-if="failed || busy || items.length < total"
        class="directory-more"
        link
        type="primary"
        :loading="busy"
        @click="more"
      >
        {{ failed ? '重新加载' : busy ? '正在读取…' : '加载更多（' + items.length + '/' + total + '）' }}
      </el-button>
    </template>
  </Disclosure>
</template>
