<script setup lang="ts">
import { ElButton, ElSelect, ElOption, ElIcon } from 'element-plus'
import { Grid, Connection, Tickets, Clock, Link, Setting } from '@element-plus/icons-vue'
import { onMounted, computed } from 'vue'
import { useWorkbench } from './stores/workbench'
import { message } from './api/http'
import Sidebar from './layouts/Sidebar.vue'
import Progress from './components/Progress.vue'
import Cleanup from './views/Cleanup.vue'
const wb = useWorkbench()
const menu = [
  ['overview', Grid, '总览'],
  ['apis', Connection, 'APIs'],
  ['plans', Tickets, 'AI计划'],
  ['runs', Clock, '执行记录'],
  ['mcp', Link, 'MCP'],
  ['settings', Setting, '设置'],
] as const
const sidebar = computed(() => ['apis', 'plans', 'runs'].includes(wb.view))
async function logout() {
  await fetch('/access/logout', { method: 'POST' })
  location.assign('/login.html')
}
onMounted(wb.refresh)
</script>
<template>
  <header>
    <strong>
      <span class="logo">A</span>
      ApiVerify
      <small>本地测试工作台</small>
    </strong>
    <span class="workspace-name">API 工作区</span>
    <el-select
      id="project-picker"
      class="project-picker"
      :model-value="wb.workspace.projectId"
      :disabled="wb.loading"
      filterable
      placeholder="选择项目"
      @change="wb.activate"
    >
      <el-option v-for="p in wb.projects" :key="p.id" :value="p.id" :label="p.name" />
    </el-select>
    <el-button id="refresh" :disabled="wb.loading" :loading="wb.loading" @click="wb.refresh">刷新</el-button>
    <span id="mcp-status">● MCP {{ wb.mcp.enabled ? '已启用' : '未启用' }}</span>
    <el-button v-if="wb.mcp.canManage === false" id="logout-access" @click="logout">退出登录</el-button>
  </header>
  <div class="shell" :class="{ 'no-sidebar': !sidebar }">
    <nav>
      <button
        v-for="[view, icon, label] in menu"
        :key="view"
        :data-view="view"
        :disabled="!wb.project || wb.loading"
        :class="{ active: view === wb.view }"
        @click="wb.navigate(view)"
      >
        <el-icon aria-hidden="true"><component :is="icon" /></el-icon>
        {{ label }}
      </button>
      <span class="local-label">LOCAL</span>
    </nav>
    <Sidebar :hidden="!sidebar" :inert="wb.loading" />
    <main id="main" :key="wb.epoch" :inert="wb.loading">
      <p v-if="!wb.project" class="empty">正在读取工作区…</p>
      <Cleanup v-else-if="wb.panel === 'cleanup'" />
      <RouterView v-else />
    </main>
  </div>
  <div id="toast" :class="{ visible: message }" role="status">{{ message }}</div>
  <Progress v-if="wb.monitorId" :key="wb.monitorId" :id="wb.monitorId" />
</template>
<style>
#toast.visible {
  display: block;
}
</style>
