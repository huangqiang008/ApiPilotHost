<script setup lang="ts">
import { ArrowDown, ArrowRight } from '@element-plus/icons-vue'
import { ElButton } from 'element-plus'
import { ref } from 'vue'
import type { Run } from '../types'
import { json } from '../utils/display'

defineProps<{ step: Run['steps'][number] }>()
const expanded = ref(false)
const groups = { headers: '请求头', path: '路径参数', query: '查询参数', cookies: 'Cookie' }
</script>

<template>
  <section v-if="step.request" class="request-details">
    <el-button
      link
      type="primary"
      :icon="expanded ? ArrowDown : ArrowRight"
      :aria-expanded="expanded"
      @click="expanded = !expanded"
    >
      请求详情
    </el-button>
    <span v-if="!step.requestSent" class="muted">未发送</span>
    <span v-if="step.attempts && step.attempts > 1" class="muted">第 {{ step.attempts }} 次</span>
    <div v-if="expanded">
      <p class="muted">敏感值以 *** 显示，上传文件仅保留文件信息。</p>
      <template v-for="(label, key) in groups" :key="key">
        <template v-if="Object.keys(step.request[key]).length">
          <strong>{{ label }}</strong>
          <pre tabindex="0">{{ json(step.request[key]) }}</pre>
        </template>
      </template>
      <strong>请求体</strong>
      <pre v-if="step.request.body != null" tabindex="0">{{ json(step.request.body) }}</pre>
      <span v-else class="muted"> 无</span>
    </div>
  </section>
</template>

<style scoped>
.request-details {
  margin: 10px 0;
}
</style>
