<script setup lang="ts">
import {
  ElButton,
  ElSelect,
  ElOption,
  ElIcon,
  ElAvatar,
  ElBreadcrumb,
  ElBreadcrumbItem,
  ElMenu,
  ElMenuItem,
  ElMenuItemGroup,
  ElTabs,
  ElTooltip,
  ElDrawer,
  ElTabPane,
} from 'element-plus'
import {
  Grid,
  Connection,
  Tickets,
  Clock,
  Link,
  Setting,
  Fold,
  Expand,
  Refresh,
  SwitchButton,
  FolderOpened,
  List,
} from '@element-plus/icons-vue'
import { computed, nextTick, ref, watch, onBeforeUnmount } from 'vue'
import { useWorkbench } from '../stores/workbench'
import Sidebar from './Sidebar.vue'
import logo from '../assets/testpilot.svg'
import type { View } from '../types'
defineProps<{ username: string }>()
defineEmits<{ logout: [] }>()
const wb = useWorkbench()
const menu = [
  ['overview', Grid, '总览'],
  ['apis', Connection, 'API 接口'],
  ['plans', Tickets, 'AI 计划'],
  ['runs', Clock, '执行记录'],
  ['mcp', Link, 'MCP 连接'],
  ['settings', Setting, '项目设置'],
] as const
const groups = [
  { name: '工作台', items: menu.slice(0, 4) },
  { name: '系统管理', items: menu.slice(4) },
]
const labelFor = (view: View) => menu.find(([id]) => id === view)![2]
const title = computed(() => labelFor(wb.view))
const directory = ref<InstanceType<typeof Sidebar>>()
const positions = new WeakMap<
  typeof wb.currentTab,
  { epoch: number; left: number; top: number; directory: number }
>()
// 点击标签和程序化跳转都会先经过此钩子。在 ElTabs 隐藏旧面板前记录位置。
function rememberPosition(_next: string | number, previous: string | number) {
  const tab = wb.tabs.find((t) => t.view === previous)
  const main = document.getElementById('main')
  if (tab && main)
    positions.set(tab, {
      epoch: tab.epoch,
      left: main.scrollLeft,
      top: main.scrollTop,
      directory: directory.value!.list!.scrollTop,
    })
  return true
}
const sidebar = computed(() => ['apis', 'plans', 'runs'].includes(wb.view))
const collapsed = ref(false),
  listOpen = ref(false)
const drawerTarget = ref<HTMLElement>()
const narrow = window.matchMedia('(max-width: 620px)')
function closeDirectory() {
  listOpen.value = false
}
narrow.addEventListener('change', closeDirectory)
onBeforeUnmount(() => narrow.removeEventListener('change', closeDirectory))
watch(() => wb.epoch, closeDirectory)
function navigate(view: View) {
  listOpen.value = false
  return wb.navigate(view)
}
watch(
  () => wb.currentTab,
  async (tab) => {
    listOpen.value = false
    await nextTick()
    const saved = positions.get(tab)
    directory.value!.list!.scrollTop = saved?.directory ?? 0
    if (saved?.epoch === tab.epoch) document.getElementById('main')?.scrollTo(saved.left, saved.top)
  },
)
watch(
  title,
  (name) => {
    document.title = (name || '工作台') + ' · TestPilot'
  },
  { immediate: true },
)
</script>
<template>
  <div class="workspace-layout" :class="{ collapsed, 'with-list': sidebar }">
    <nav aria-label="主菜单">
      <div class="brand">
        <img :src="logo" alt="" />
        <span>TestPilot</span>
      </div>
      <el-menu :default-active="wb.view" aria-label="主菜单">
        <el-menu-item-group v-for="group in groups" :key="group.name" :title="group.name">
          <el-tooltip
            v-for="[view, icon, label] in group.items"
            :key="view"
            :content="label"
            placement="right"
            :show-after="600"
          >
            <el-menu-item
              :index="view"
              :data-view="view"
              :aria-label="label"
              :aria-current="view === wb.view ? 'page' : undefined"
              :disabled="wb.loading"
              :tabindex="wb.loading ? -1 : 0"
              @keydown.enter.prevent="navigate(view)"
              @keydown.space.prevent="navigate(view)"
              @click="navigate(view)"
            >
              <el-icon aria-hidden="true"><component :is="icon" /></el-icon>
              <span>{{ label }}</span>
            </el-menu-item>
          </el-tooltip>
        </el-menu-item-group>
      </el-menu>
      <el-tooltip :show-after="600" :content="collapsed ? '展开菜单' : '收起菜单'">
        <el-button
          id="collapse-menu"
          :aria-label="collapsed ? '展开菜单' : '收起菜单'"
          :aria-expanded="!collapsed"
          @click="collapsed = !collapsed"
        >
          <template #icon>
            <el-icon><component :is="collapsed ? Expand : Fold" /></el-icon>
          </template>
          <span>收起菜单</span>
        </el-button>
      </el-tooltip>
    </nav>
    <header class="topbar">
      <el-button
        v-if="sidebar"
        id="toggle-list"
        aria-label="切换列表"
        :aria-expanded="listOpen"
        @click="listOpen = !listOpen"
      >
        <el-icon><List /></el-icon>
      </el-button>
      <el-breadcrumb class="crumb" separator="/">
        <el-breadcrumb-item>
          <el-button link @click="navigate('overview')" :disabled="wb.loading">工作台</el-button>
        </el-breadcrumb-item>
        <el-breadcrumb-item>{{ title }}</el-breadcrumb-item>
      </el-breadcrumb>
      <div class="project-picker">
        <el-select
          id="project-picker"
          aria-label="选择项目"
          :model-value="wb.workspace.projectId"
          :disabled="wb.loading"
          filterable
          placeholder="选择项目"
          @change="wb.activate"
        >
          <template #prefix>
            <el-icon><FolderOpened /></el-icon>
          </template>
          <el-option v-for="p in wb.projects" :key="p.id" :value="p.id" :label="p.name" />
        </el-select>
      </div>
      <el-tooltip :show-after="600" content="刷新工作台并重新加载所有标签页，未保存的输入将被清空">
        <el-button
          id="refresh"
          aria-label="刷新工作台"
          :icon="Refresh"
          :disabled="wb.loading"
          :loading="wb.loading"
          @click="wb.refresh"
        >
          刷新
        </el-button>
      </el-tooltip>
      <el-button
        id="mcp-status"
        :class="{ enabled: wb.mcp.enabled }"
        :disabled="wb.loading"
        @click="navigate('mcp')"
      >
        MCP {{ wb.mcp.enabled ? '已启用' : '未启用' }}
      </el-button>
      <el-tooltip :content="username" :show-after="600">
        <div class="account">
          <el-avatar class="avatar">{{ Array.from(username)[0]?.toUpperCase() }}</el-avatar>
          <span class="username">{{ username }}</span>
        </div>
      </el-tooltip>
      <el-tooltip :show-after="600" content="退出登录">
        <el-button id="logout-access" aria-label="退出登录" @click="$emit('logout')">
          <template #icon>
            <el-icon><SwitchButton /></el-icon>
          </template>
          <span>退出登录</span>
        </el-button>
      </el-tooltip>
    </header>
    <el-tabs
      class="workspace-tabs"
      :before-leave="rememberPosition"
      :model-value="wb.view"
      @tab-change="navigate($event as View)"
      @tab-remove="wb.closeTab($event as View)"
    >
      <el-tab-pane
        v-for="tab in wb.tabs"
        :key="tab.view"
        :name="tab.view"
        :label="labelFor(tab.view)"
        :closable="tab.view !== 'overview'"
        :disabled="wb.loading"
      >
        <template #label>
          <span :data-tab="tab.view" @auxclick.middle.prevent="wb.closeTab(tab.view)">
            {{ labelFor(tab.view) }}
          </span>
        </template>
        <main :id="wb.view === tab.view ? 'main' : undefined" :key="tab.epoch" :inert="wb.loading">
          <slot :tab="tab" />
        </main>
      </el-tab-pane>
    </el-tabs>
    <el-drawer
      v-model="listOpen"
      direction="ltr"
      append-to-body
      class="directory-drawer"
      size="min(305px, 90vw)"
      :with-header="false"
      :title="title + '目录'"
    >
      <div ref="drawerTarget" class="directory-target" />
    </el-drawer>
    <!-- 目录只挂载一次，移动端打开抽屉时移入，保留搜索和分组状态。 -->
    <Teleport :to="drawerTarget || 'body'" :disabled="!drawerTarget || !listOpen">
      <Sidebar ref="directory" :hidden="!sidebar" :inert="wb.loading" />
    </Teleport>
  </div>
</template>
