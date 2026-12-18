import { defineStore } from 'pinia'
import { ref, shallowRef, watch } from 'vue'
import type { DebugResponse } from '../api/executions'
import { useWorkbench } from './workbench'

interface DebugEntry extends DebugResponse {
  apiId: string
  environment: string
  time: string
}

// 仅在当前页面内保留最近十次响应，不保存输入、上传文件或环境凭据。
export const useApiDebug = defineStore('apiDebug', () => {
  const wb = useWorkbench()
  const environmentId = ref('')
  const history = shallowRef<DebugEntry[]>([])
  watch(
    () => wb.workspace.projectId,
    () => {
      history.value = []
      environmentId.value = ''
    },
    { flush: 'sync' },
  )
  function record(apiId: string, environment: string, result: DebugResponse) {
    history.value = [
      { ...result, apiId, environment, time: new Date().toLocaleTimeString() },
      ...history.value.slice(0, 9),
    ]
  }
  function clear(apiId: string) {
    history.value = history.value.filter((item) => item.apiId !== apiId)
  }
  return { environmentId, history, record, clear }
})
