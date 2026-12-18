import { ElMessage, ElMessageBox, type MessageHandler } from 'element-plus'

let current: MessageHandler | undefined
export function clearMessage() {
  current?.close()
  current = undefined
}
export function toast(text: string, type: 'info' | 'error' = 'info') {
  clearMessage()
  current = ElMessage({ message: text, type, placement: 'bottom-right', duration: 7000, showClose: true })
}
export function showError(e: unknown) {
  toast(e instanceof Error ? e.message : String(e), 'error')
}

function onCancel(reason: unknown): false {
  if (reason === 'cancel' || reason === 'close') return false
  throw reason
}

export function confirmAction(text: string, action: string) {
  return ElMessageBox.confirm(text, '请确认操作', {
    type: 'warning',
    customClass: 'workspace-confirm',
    confirmButtonText: action,
    cancelButtonText: '取消',
    closeOnClickModal: false,
    autofocus: false,
  }).then(() => true, onCancel)
}

export async function askProjectName() {
  const result = await ElMessageBox.prompt('项目名称', '新建项目', {
    confirmButtonText: '创建',
    cancelButtonText: '取消',
    inputValidator: (value) => !!value?.trim() || '请输入项目名称',
  }).catch(onCancel)
  return result ? result.value.trim() : ''
}

export function useNotifications() {
  return { clearMessage, toast, showError }
}
