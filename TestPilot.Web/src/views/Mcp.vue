<script setup lang="ts">
import { setMcpConfig } from '../api/mcp'
import {
  ElButton,
  ElInput,
  ElSelect,
  ElOption,
  ElTable,
  ElTableColumn,
  ElTabs,
  ElTabPane,
  ElCard,
  ElFormItem,
  ElForm,
} from 'element-plus'
import { CopyDocument } from '@element-plus/icons-vue'
import { computed, ref } from 'vue'
import { followUpSteps, projectSteps, tools } from './mcpGuide'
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
const guideTab = ref('tools')
const sections = [
  {
    title: '从录入接口到验证订单',
    intro: '把“订单”换成你的业务，在同一段智能体对话中逐步发送。先核对上一步的结果，再发送确认指令。',
    steps: projectSteps,
  },
  {
    title: '按需执行与分析',
    intro: '按任务选择一项。涉及历史结果时，请提供对应的运行或批次 ID。',
    steps: followUpSteps,
  },
]
const projectHint = computed(
  () => `目标项目为“${wb.project?.name}”，需要项目 ID 时传 project_id=${wb.workspace.projectId}。`,
)
function copyExample(name: string, example: string) {
  return copy(projectHint.value + '请使用 ' + name + ' 工具。' + example, '示例')
}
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
async function copy(text: string, label: string) {
  try {
    await navigator.clipboard.writeText(text)
  } catch {
    // 局域网 HTTP 页面通常没有 Clipboard API。
    const input = document.createElement('textarea')
    input.value = text
    input.style.cssText = 'position:fixed;opacity:0;top:0;left:0'
    const previous = document.activeElement
    document.body.append(input)
    try {
      input.select()
      if (!document.execCommand?.('copy')) return toast('请手动复制' + label + '文本')
    } finally {
      input.remove()
      if (previous instanceof HTMLElement) previous.focus({ preventScroll: true })
    }
  }
  toast(label + '已复制')
}
</script>
<template>
  <h1>MCP 连接</h1>
  <el-card shadow="never" v-if="!wb.mcp.canManage" class="card">
    <p>请登录工作台后管理 MCP 连接。</p>
  </el-card>
  <template v-else>
    <el-card shadow="never" class="card">
      <div class="service">
        <div>
          <h2>
            连接服务
            <span :class="wb.mcp.enabled ? 'pass' : 'muted'">{{ wb.mcp.enabled ? '已启用' : '未启用' }}</span>
          </h2>
          <code class="muted">{{ wb.mcp.endpoint }}</code>
        </div>
        <div class="actions">
          <el-button id="disable-mcp" :disabled="busy || !wb.mcp.enabled" @click="toggle(false)">
            关闭并撤销密钥
          </el-button>
          <el-button id="enable-mcp" type="primary" :disabled="busy" @click="toggle(true)">
            {{ wb.mcp.enabled ? '生成配置' : '启用并生成配置' }}
          </el-button>
        </div>
      </div>
      <p class="muted">
        启用后本机进程均可访问。将配置添加到智能体客户端，重新加载后确认能看到 {{ tools.length }} 个以
        testpilot_ 开头的工具。无需另配 AI 服务。
      </p>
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
        <el-button id="copy-mcp" @click="copy(config[format], '配置')">复制配置</el-button>
      </el-form>
    </el-card>
    <el-tabs v-model="guideTab" class="card guide">
      <el-tab-pane label="工具使用说明" name="tools">
        <p class="subline">
          展开更多示例，选择要交给智能体的任务。复制时会带上工具名和当前项目
          ID。请替换业务名称，核对环境后再发送执行指令。
        </p>
        <el-table :data="tools" :show-header="false" row-key="name">
          <el-table-column>
            <template #default="{ row }">
              <div class="tool">
                <strong>{{ row.title }}</strong>
                <code>{{ row.name }}</code>
                <span>{{ row.example }}</span>
                <el-button
                  link
                  type="primary"
                  :icon="CopyDocument"
                  :aria-label="'复制示例 · ' + row.title"
                  @click="copyExample(row.name, row.example)"
                >
                  复制示例
                </el-button>
              </div>
              <details v-if="row.more" class="more">
                <summary>
                  更多示例（{{ row.more.length }}） ·
                  {{ row.more.map((item: { title: string }) => item.title).join('、') }}
                </summary>
                <div v-for="item in row.more" :key="item.title" class="tool extra">
                  <strong>{{ item.title }}</strong>
                  <span>{{ item.example }}</span>
                  <el-button
                    link
                    type="primary"
                    :icon="CopyDocument"
                    :aria-label="'复制示例 · ' + item.title"
                    @click="copyExample(row.name, item.example)"
                  >
                    复制示例
                  </el-button>
                </div>
              </details>
            </template>
          </el-table-column>
        </el-table>
      </el-tab-pane>
      <el-tab-pane label="完整项目流程" name="project">
        <section v-for="section in sections" :key="section.title">
          <h2>{{ section.title }}</h2>
          <p class="subline">{{ section.intro }}</p>
          <ol class="steps">
            <li v-for="step in section.steps" :key="step.title">
              <h3>{{ step.title }}</h3>
              <p>{{ step.hint }}</p>
              <div class="prompt">
                <span>{{ step.prompt }}</span>
                <el-button
                  link
                  type="primary"
                  :icon="CopyDocument"
                  :aria-label="'复制指令 · ' + step.title"
                  @click="copy(projectHint + step.prompt, '指令')"
                >
                  复制指令
                </el-button>
              </div>
            </li>
          </ol>
        </section>
      </el-tab-pane>
    </el-tabs>
  </template>
</template>

<style scoped>
.service,
.actions,
.prompt {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 12px;
  margin: 0;
  overflow-wrap: anywhere;
}
.service h2,
.guide h2 {
  margin: 0 0 4px;
}
.service h2 span {
  font-size: 13px;
  margin-left: 6px;
}
.actions .el-button {
  margin: 0;
}
.service + p {
  margin: 10px 0 0;
}
#connection-config {
  margin-top: 16px;
}
.guide {
  container-type: inline-size;
  padding-top: 4px;
}
.guide .subline {
  margin-bottom: 12px;
}
.tool {
  display: grid;
  grid-template-columns: 260px 1fr auto;
  grid-template-areas: 'title example copy' 'name example copy';
  column-gap: 16px;
  align-items: center;
  padding: 4px 0;
  font-size: 13px;
  word-break: normal;
  overflow-wrap: anywhere;
}
.tool strong {
  grid-area: title;
  color: var(--text);
  font-size: 14px;
}
.tool code {
  grid-area: name;
  font-size: 12px;
}
.tool > span {
  grid-area: example;
}
.tool .el-button {
  grid-area: copy;
}
.more summary {
  cursor: pointer;
  padding: 4px 0;
  font-size: 13px;
  color: var(--accent);
  word-break: normal;
}
.extra {
  padding: 10px 0;
  border-top: 1px solid var(--el-border-color-lighter);
  grid-template-areas: 'title example copy';
}
.extra strong {
  font-size: 13px;
}
section + section {
  margin-top: 24px;
  padding-top: 20px;
  border-top: 1px solid var(--el-border-color);
}
.steps {
  list-style: none;
  padding: 0;
  margin: 0;
  counter-reset: step;
}
.steps li {
  position: relative;
  padding: 0 0 20px 38px;
  counter-increment: step;
  font-size: 13px;
}
.steps li:last-child {
  padding-bottom: 0;
}
.steps li::before {
  content: counter(step);
  position: absolute;
  left: 0;
  width: 26px;
  line-height: 26px;
  text-align: center;
  border-radius: 50%;
  color: var(--accent);
  background: var(--el-color-primary-light-9);
  font-weight: 600;
}
.steps h3 {
  margin: 0;
  line-height: 26px;
  color: var(--text);
}
.steps p {
  margin: 3px 0 8px;
  color: var(--muted);
}
.prompt {
  background: var(--panel);
  padding: 10px 14px;
  border-radius: 6px;
}
.prompt span {
  flex: 1 1 360px;
}
@container (max-width: 690px) {
  .tool {
    grid-template-columns: 1fr auto;
    grid-template-areas: 'title copy' 'name name' 'example example';
    gap: 3px 6px;
  }
  .prompt {
    justify-content: flex-end;
  }
}
</style>
