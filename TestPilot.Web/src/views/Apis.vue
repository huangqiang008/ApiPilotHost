<script setup lang="ts">
import Disclosure from '../components/Disclosure.vue'
import { ElButton, ElEmpty } from 'element-plus'
import { computed } from 'vue'
import { useWorkbench } from '../stores/workbench'
import { json, groupBy } from '../utils/display'
import SchemaTree from '../components/SchemaTree.vue'
import SchemaNode from '../components/SchemaNode.vue'
const wb = useWorkbench(),
  api = computed(() => wb.api)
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
  <template v-if="api">
    <div class="section-head">
      <h1>{{ api.name }}</h1>
      <el-button
        id="delete-api"
        type="danger"
        plain
        :disabled="wb.deleting"
        @click="wb.remove('apis', [api.id])"
      >
        删除接口
      </el-button>
    </div>
    <div class="route">
      <span class="method">{{ api.method }}</span>
      <code>{{ api.path }}</code>
    </div>
    <h3>接口说明</h3>
    <p class="desc">{{ api.description || '暂无说明，可让智能体根据源码补充。' }}</p>
    <h3>请求参数</h3>
    <ul v-if="groups.length" class="schema-tree parameter-tree">
      <li class="schema-node" v-for="[where, items] in groups" :key="where">
        <Disclosure open>
          <template #title>
            <span class="tree-name">
              <code>{{ labels[where] || where }}</code>
              <span class="tree-type">{{ items.length }} 项</span>
            </span>
          </template>
          <ul class="schema-tree">
            <SchemaNode v-for="field in items" :key="field.name" :field="field" :depth="0" />
          </ul>
        </Disclosure>
      </li>
    </ul>
    <p v-else class="muted">没有显式声明的参数。</p>
    <h3>请求体</h3>
    <SchemaTree v-if="api.requestSchema" :schema="api.requestSchema" :depth="0" />
    <p v-else class="muted">无请求体定义。</p>
    <h3>响应结构</h3>
    <ul class="schema-tree response-tree">
      <li v-for="r in responses" :key="r.code" class="schema-node">
        <Disclosure open>
          <template #title>
            <span class="tree-name">
              <code>HTTP {{ r.code }}</code>
              <span class="tree-type">{{ r.media || '无媒体类型' }}</span>
              <span class="tree-description">{{ r.description }}</span>
            </span>
          </template>
          <SchemaTree v-if="r.schema" :schema="r.schema" :depth="1" />
          <p v-else class="tree-unknown">响应未定义 Schema。</p>
          <div v-if="r.example !== undefined" class="tree-example">
            <span>响应示例</span>
            <pre>{{ json(r.example) }}</pre>
          </div>
        </Disclosure>
      </li>
    </ul>
    <template v-if="api.notes">
      <h3>业务说明</h3>
      <p class="desc">{{ api.notes }}</p>
    </template>
  </template>
  <template v-else>
    <h1>APIs</h1>
    <el-empty description="让智能体通过MCP扫描项目并补充说明，接口会显示在这里。" />
  </template>
</template>
