<script setup lang="ts">
import { ref } from 'vue'
import { ElSelect, ElOption } from 'element-plus'
import { directory, type Entry } from '../api/directory'
import { showError } from '../composables/useNotifications'

const props = defineProps<{ project: string; multiple?: boolean }>()
const model = defineModel<string | string[]>({ required: true })
const items = ref<Entry[]>([])
const loading = ref(false)
let epoch = 0
async function search(search: string) {
  const current = ++epoch
  loading.value = true
  try {
    const data = await directory({ projectId: props.project, kind: 'apis', search }, 'page')
    if (current === epoch) items.value = data.items
  } catch (e) {
    if (current === epoch) showError(e)
  } finally {
    if (current === epoch) loading.value = false
  }
}
</script>
<template>
  <el-select
    v-model="model"
    :multiple="multiple"
    :loading="loading"
    filterable
    remote
    clearable
    :value-on-clear="multiple ? undefined : ''"
    :remote-method="search"
    placeholder="输入接口名称或路径搜索"
    @visible-change="(open: boolean) => open && search('')"
  >
    <el-option
      v-for="a in items"
      :key="a.id"
      :value="a.id"
      :label="a.method + ' ' + a.path + ' · ' + a.name"
    />
  </el-select>
</template>
