<script setup lang="ts">
import { ElButton, ElInput, ElSelect, ElOption } from 'element-plus'
import { ref } from 'vue'
import { request, toast } from '../api/http'
import { useWorkbench } from '../stores/workbench'
import type { McpConfig } from '../types'
const wb = useWorkbench()
const origin = import.meta.env.DEV ? 'http://127.0.0.1:17882' : location.origin
const format = ref('codex'),
  config = ref<Record<string, string>>(),
  busy = ref(false)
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
    const response = await request<McpConfig>('mcp/config', 'PUT', { enabled, baseUrl: origin })
    wb.mcp.enabled = response.enabled
    config.value = response.configuration
    if (response.message) toast(response.message)
  } finally {
    busy.value = false
  }
}
async function copy() {
  if (config.value) {
    await navigator.clipboard.writeText(config.value[format.value])
    toast('配置已复制')
  }
}
</script>
<template>
  <h1>MCP</h1>
  <section v-if="wb.mcp.canManage === false" class="card">
    <p>MCP工具调用和连接配置仅允许在工作台所在电脑上操作。</p>
    <p class="muted">局域网登录后可以准备输入、调整执行角色、执行计划和查看报告。</p>
  </section>
  <template v-else>
    <p class="subline">使用当前智能体维护接口与计划，无需另配AI服务。</p>
    <section class="card">
      <h2>连接服务{{ wb.mcp.enabled ? '已启用' : '未启用' }}</h2>
      <p class="muted">{{ origin }}/api/apiverify/mcp</p>
      <div class="actions">
        <el-button id="disable-mcp" :disabled="busy" @click="toggle(false)">关闭</el-button>
        <el-button id="enable-mcp" type="primary" :disabled="busy" @click="toggle(true)">
          启用并生成配置
        </el-button>
      </div>
      <div v-if="config" id="connection-config">
        <label>
          客户端
          <el-select id="mcp-format" v-model="format">
            <el-option value="codex" label="Codex" />
            <el-option value="claude" label="Claude Desktop" />
            <el-option value="cursor" label="Cursor" />
          </el-select>
        </label>
        <el-input
          type="textarea"
          id="mcp-config"
          class="code"
          :rows="8"
          readonly
          :model-value="config[format]"
        />
        <el-button id="copy-mcp" @click="copy">复制配置</el-button>
      </div>
    </section>
    <table>
      <thead>
        <tr>
          <th>工具</th>
          <th>作用</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="[name, desc] in tools" :key="name">
          <td>
            <code>apiverify_{{ name }}</code>
          </td>
          <td>{{ desc }}</td>
        </tr>
      </tbody>
    </table>
    <p class="muted">启用后本机进程均可访问，执行必须明确触发。连接配置不代表客户端已连接。</p>
  </template>
</template>
