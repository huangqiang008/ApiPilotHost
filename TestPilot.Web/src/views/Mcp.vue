<script setup lang="ts">
import { setMcpConfig } from '../api/mcp'
import {
  ElButton,
  ElInput,
  ElSelect,
  ElOption,
  ElTable,
  ElTableColumn,
  ElCard,
  ElFormItem,
  ElForm,
} from 'element-plus'
import { computed, ref } from 'vue'
import { useNotifications } from '../composables/useNotifications'
import { useWorkbench } from '../stores/workbench'
const { toast } = useNotifications()
const wb = useWorkbench()
const format = ref('codex'),
  localConfig = ref<Record<string, string>>(),
  lanConfig = ref<Record<string, string>>(),
  useLan = ref(false),
  busy = ref(false)
const config = computed(() => (useLan.value ? lanConfig.value : localConfig.value))
const tools = [
  ['scan_apis', '扫描、预览和应用接口'],
  ['get_apis', '搜索及读取接口'],
  ['complete_descriptions', '根据源码补充并保存说明'],
  ['get_plan_context', '读取计划、接口及设计上下文'],
  ['save_plans', '创建或更新计划'],
  ['validate_plan', '检查执行条件'],
  ['execute_plan', '明确启动测试'],
  ['execution', '查询进度、报告或停止'],
]
async function toggle(enabled: boolean) {
  busy.value = true
  try {
    const response = await setMcpConfig(enabled)
    wb.mcp.enabled = response.enabled
    localConfig.value = response.isLan ? undefined : response.configuration
    lanConfig.value = response.isLan ? response.configuration : response.lanConfiguration
    useLan.value = !!response.isLan
    if (response.message) toast(response.message)
  } finally {
    busy.value = false
  }
}
async function copy() {
  if (!config.value) return
  try {
    await navigator.clipboard.writeText(config.value[format.value])
    toast('配置已复制')
  } catch {
    // 局域网 HTTP 页面通常没有 Clipboard API。
    const input = document.querySelector<HTMLTextAreaElement>('#mcp-config')
    input?.focus()
    input?.select()
    toast(input && document.execCommand('copy') ? '配置已复制' : '请手动复制配置文本')
  }
}
</script>
<template>
  <h1>MCP</h1>
  <el-card shadow="never" v-if="!wb.mcp.canManage" class="card">
    <p>请登录工作台后管理 MCP 连接。</p>
  </el-card>
  <template v-else>
    <p class="subline">使用当前智能体维护接口与计划，无需另配AI服务。</p>
    <el-card shadow="never" class="card">
      <h2>连接服务{{ wb.mcp.enabled ? '已启用' : '未启用' }}</h2>
      <p class="muted">{{ wb.mcp.endpoint }}</p>
      <div class="actions">
        <el-button id="disable-mcp" :disabled="busy || !wb.mcp.enabled" @click="toggle(false)">关闭并撤销密钥</el-button>
        <el-button id="enable-mcp" type="primary" :disabled="busy" @click="toggle(true)">
          {{ wb.mcp.enabled ? '生成配置' : '启用并生成配置' }}
        </el-button>
      </div>
      <el-form v-if="config" label-position="top" @submit.prevent id="connection-config">
        <el-form-item v-if="localConfig && lanConfig" label="连接方式">
          <el-select v-model="useLan" id="mcp-transport">
            <el-option :value="false" label="本机" />
            <el-option :value="true" label="局域网" />
          </el-select>
        </el-form-item>
        <el-form-item label="客户端">
          <el-select id="mcp-format" v-model="format">
            <el-option value="codex" label="Codex" />
            <el-option value="claude" label="Claude Desktop" />
            <el-option value="cursor" label="Cursor" />
          </el-select>
        </el-form-item>
        <p v-if="useLan" class="muted">
          局域网配置包含共享密钥，持有者可调用全部工具。仅限可信内网使用，请勿公开或提交到代码仓库。
        </p>
        <p v-if="useLan && format === 'claude'" class="muted">
          在客户端安装 TestPilot 桥接程序，并将 command 改为客户端上 TestPilot.Api 的完整路径。
        </p>
        <el-input
          type="textarea"
          id="mcp-config"
          class="code"
          :rows="8"
          readonly
          :model-value="config[format]"
        />
        <el-button id="copy-mcp" @click="copy">复制配置</el-button>
      </el-form>
    </el-card>
    <el-table :data="tools">
      <el-table-column label="工具" min-width="235">
        <template #default="{ row }">
          <code>testpilot_{{ row[0] }}</code>
        </template>
      </el-table-column>
      <el-table-column label="作用" min-width="180">
        <template #default="{ row }">{{ row[1] }}</template>
      </el-table-column>
    </el-table>
    <p class="muted">启用后本机进程均可访问，执行必须明确触发。连接配置不代表客户端已连接。</p>
  </template>
</template>
