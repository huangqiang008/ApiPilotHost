<script setup lang="ts">
import Disclosure from '../components/Disclosure.vue'
import { ElButton, ElEmpty, ElIcon, ElTabs, ElTabPane, ElTag } from 'element-plus'
import { computed, defineAsyncComponent, ref, shallowRef, watch } from 'vue'
import type { Api } from '../types'
import { apiDetail } from '../api/directory'
import { showError, toast } from '../composables/useNotifications'
import { useWorkbench } from '../stores/workbench'
import { json, groupBy } from '../utils/display'
import SchemaTree from '../components/SchemaTree.vue'
import DetailHeader from '../components/DetailHeader.vue'
import { CopyDocument, InfoFilled, Back, VideoPlay, Document } from '@element-plus/icons-vue'
import { children, resolveSchema } from '../utils/schema'
const ApiDebug = defineAsyncComponent(() => import('../components/ApiDebug.vue'))
const wb = useWorkbench()
const api = shallowRef<Api>()
const debugging = ref(false)
const opened = ref(false)
function toggleDebug() {
  opened.value = true
  debugging.value = !debugging.value
  document.getElementById('main')?.scrollTo(0, 0)
}
const requestTab = ref('params')
const bodyCount = computed(() => {
  if (!api.value?.requestSchema) return 0
  return children(resolveSchema(api.value.requestSchema, wb.workspace.schemas)).length || 1
})
const description = computed(() => {
  const text = api.value?.description?.trim() || ''
  const source = text.match(/^源码[：:]\s*([^\r\n]+)/)
  const lines = text
    .slice(source?.[0].length ?? 0)
    .trim()
    .split(/\r?\n/)
  if (lines.length > 1 && lines.at(-1)?.trim() === api.value?.name) lines.pop()
  return { source: source?.[1], text: lines.join('\n').trim() }
})
const descriptionEl = ref<HTMLElement>()
const descriptionExpanded = ref(false)
const descriptionOverflows = ref(false)
watch(descriptionEl, (el, _, cleanup) => {
  descriptionExpanded.value = descriptionOverflows.value = false
  if (!el) return
  const observer = new ResizeObserver(() => {
    if (!el.clientWidth) return
    const lineHeight = parseFloat(getComputedStyle(el).lineHeight)
    descriptionOverflows.value = el.scrollHeight > Math.round(lineHeight * 2)
    if (!descriptionOverflows.value) descriptionExpanded.value = false
  })
  observer.observe(el)
  cleanup(() => observer.disconnect())
})
async function copyPath(path: string) {
  try {
    await navigator.clipboard.writeText(path)
    toast('已复制接口路径')
  } catch {
    toast('无法访问剪贴板，请选中路径手动复制。', 'error')
  }
}
const busy = ref(false)
const failed = ref(false)
const retry = ref(0)
// 选择接口会重建详情面板，默认打开排序第一条。旧项目和旧面板的响应不能覆盖当前选择。
watch(
  [() => wb.workspace, retry],
  async ([workspace], _, cleanup) => {
    const id = wb.apiId
    let stale = false
    cleanup(() => {
      stale = true
    })
    api.value = undefined
    opened.value = debugging.value = false
    busy.value = true
    failed.value = false
    try {
      const result = await apiDetail(workspace.projectId, id)
      if (stale || workspace !== wb.workspace || wb.apiId !== id) return
      api.value = result.api
      requestTab.value = !result.api?.parameters?.length && result.api?.requestSchema ? 'body' : 'params'
      if (!id && result.api) wb.apiId = result.api.id
    } catch (e) {
      if (!stale && workspace === wb.workspace && wb.apiId === id) {
        failed.value = true
        showError(e)
      }
    } finally {
      if (!stale) busy.value = false
    }
  },
  { immediate: true },
)
const labels: Record<string, string> = {
  query: '查询参数',
  header: '请求头',
  cookie: 'Cookie',
  path: '路径参数',
}
const groups = computed(() => groupBy(api.value?.parameters || [], (p) => p.in))
// 展示每个状态码的首种媒体类型，保留 OpenAPI 中的响应示例。
const responses = computed(() =>
  Object.entries(api.value?.responses || {}).map(([code, r]) => {
    const [media, data] = Object.entries(r?.content || {})[0] || []
    return {
      code,
      media,
      description: r?.description,
      schema: data?.schema,
      example: data?.example ?? Object.values(data?.examples || {})[0]?.value,
    }
  }),
)
</script>
<template>
  <p v-if="busy" class="muted" role="status">正在读取接口详情…</p>
  <el-button v-else-if="failed" @click="retry++">重新读取接口</el-button>
  <template v-else-if="api">
    <DetailHeader
      :title="api.name"
      delete-id="delete-api"
      delete-label="删除当前接口"
      :disabled="wb.deleting"
      @remove="wb.remove('apis', [api.id])"
    >
      <template #actions>
        <el-button
          id="toggle-api-debug"
          :type="debugging ? 'default' : 'primary'"
          :icon="debugging ? Document : VideoPlay"
          @click="toggleDebug"
        >
          {{ debugging ? '接口文档' : '调试接口' }}
        </el-button>
      </template>
      <div class="route">
        <span class="method" :class="api.method.toLowerCase()">{{ api.method }}</span>
        <code :title="api.path">{{ api.path }}</code>
        <el-button
          class="bar-icon"
          text
          :icon="CopyDocument"
          aria-label="复制接口路径"
          title="复制接口路径"
          @click="copyPath(api.path)"
        />
      </div>
    </DetailHeader>
    <ApiDebug v-if="opened" v-show="debugging" :api="api" />
    <div v-show="!debugging">
      <section class="card api-section">
        <h2 class="card-heading">
          <el-icon><InfoFilled /></el-icon>
          接口说明
          <el-button
            v-if="descriptionOverflows"
            link
            type="primary"
            :aria-expanded="descriptionExpanded"
            aria-controls="api-description"
            @click="descriptionExpanded = !descriptionExpanded"
          >
            {{ descriptionExpanded ? '收起' : '展开' }}
          </el-button>
          <code v-if="description.source" class="muted">{{ description.source }}</code>
        </h2>
        <p id="api-description" ref="descriptionEl" class="desc" :class="{ collapsed: !descriptionExpanded }">
          {{ description.text || (description.source ? '' : '暂无说明，可让智能体根据源码补充。') }}
        </p>
      </section>
      <section class="card api-section request-tabs">
        <code v-if="requestTab === 'body' && api.requestContentType" class="media-type muted">
          {{ api.requestContentType }}
        </code>
        <el-tabs v-model="requestTab">
          <el-tab-pane name="params">
            <template #label>
              请求参数
              <span class="directory-count">{{ api.parameters?.length || 0 }}</span>
            </template>
            <Disclosure v-for="[where, items] in groups" :key="where" open>
              <template #title>{{ labels[where] || where }} · {{ items.length }} 项</template>
              <SchemaTree :parameters="items" />
            </Disclosure>
            <p v-if="!groups.length" class="muted">没有显式声明的参数。</p>
          </el-tab-pane>
          <el-tab-pane name="body">
            <template #label>
              请求体
              <span class="directory-count">{{ bodyCount }}</span>
            </template>
            <SchemaTree
              v-if="api.requestSchema"
              :schema="api.requestSchema"
              :required="api.requestBodyRequired"
            />
            <p v-else class="muted">无请求体定义。</p>
          </el-tab-pane>
        </el-tabs>
      </section>
      <section class="card api-section">
        <h2 class="card-heading">
          <el-icon><Back /></el-icon>
          响应结构
        </h2>
        <Disclosure v-for="r in responses" :key="r.code" open>
          <template #title>
            <el-tag :type="r.code.startsWith('2') ? 'success' : 'info'" size="small">
              HTTP {{ r.code }}
            </el-tag>
            {{ r.description }}
            <code class="muted">{{ r.media || '无媒体类型' }}</code>
          </template>
          <SchemaTree v-if="r.schema" :schema="r.schema" response />
          <p v-else class="tree-unknown">响应未定义 Schema。</p>
          <div v-if="r.example !== undefined" class="tree-example">
            <span>响应示例</span>
            <pre>{{ json(r.example) }}</pre>
          </div>
        </Disclosure>
        <p v-if="!responses.length" class="muted">无响应定义。</p>
      </section>
      <section class="card api-section" v-if="api.notes">
        <h2 class="card-heading">业务说明</h2>
        <p class="desc">{{ api.notes }}</p>
      </section>
    </div>
  </template>
  <template v-else>
    <h1>APIs</h1>
    <el-empty description="让智能体通过MCP扫描项目并补充说明，接口会显示在这里。" />
  </template>
</template>
