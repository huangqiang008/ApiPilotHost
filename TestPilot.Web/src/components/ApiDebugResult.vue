<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ElButton, ElSelect, ElOption, ElTag } from 'element-plus'
import { CopyDocument } from '@element-plus/icons-vue'
import { useApiDebug } from '../stores/apiDebug'
import { toast } from '../composables/useNotifications'
import { json } from '../utils/display'

const props = defineProps<{ apiId: string; busy: boolean }>()
const debug = useApiDebug()
const history = computed(() => debug.history.filter((item) => item.apiId === props.apiId))
const index = ref(0)
watch(
  () => history.value[0],
  () => {
    index.value = 0
  },
)
const result = computed(() => history.value[index.value])
const content = computed(() => {
  const body = result.value?.responseBody
  return body == null ? '' : typeof body === 'string' ? body : json(body)
})
async function copy() {
  try {
    await navigator.clipboard.writeText(content.value)
    toast('已复制响应内容')
  } catch {
    toast('无法访问剪贴板，请手动复制响应内容。', 'error')
  }
}
</script>
<template>
  <section id="debug-result" class="card api-section" aria-live="polite">
    <h2 class="card-heading">
      响应结果
      <span v-if="busy" class="muted">正在请求…</span>
      <template v-else-if="result">
        <el-tag :type="result.passed ? 'success' : 'danger'">
          {{ result.statusCode ? 'HTTP ' + result.statusCode : '请求失败' }}
        </el-tag>
        <span class="muted">{{ result.elapsedMs }} ms</span>
        <el-button :icon="CopyDocument" :disabled="!content" link @click="copy">复制响应</el-button>
      </template>
    </h2>
    <template v-if="result && !busy">
      <div class="debug-history">
        <span class="muted">调试记录</span>
        <el-select v-model="index" size="small" aria-label="调试记录">
          <el-option
            v-for="(entry, i) in history"
            :key="i"
            :value="i"
            :label="entry.time + ' · ' + entry.environment + ' · ' + (entry.statusCode || '失败')"
          />
        </el-select>
        <el-button link @click="debug.clear(apiId)">清空</el-button>
      </div>
      <p v-if="result.url" class="muted">
        <code>{{ result.url }}</code>
      </p>
      <p v-if="result.error" class="fail">{{ result.error }}</p>
      <pre v-if="content" tabindex="0">{{ content }}</pre>
      <p v-else-if="!result.error" class="muted">响应正文为空。</p>
    </template>
    <p v-else-if="!busy" class="muted">
      发送后在这里查看响应。调试记录仅在当前页面保留，不计入计划执行记录。
    </p>
  </section>
</template>
<style scoped>
.debug-history {
  display: grid;
  grid-template-columns: auto minmax(0, 270px) auto;
  align-items: center;
  gap: 10px;
  justify-content: start;
  padding: 0 18px 14px;
}
pre {
  background: var(--panel);
  border-width: 1px 0 0;
  border-radius: 0;
  margin: 0;
  padding: 14px 18px;
}
</style>
