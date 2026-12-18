import { computed, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { directory, type DirectoryFilter, type Entry } from '../api/directory'
import { showError } from './useNotifications'

// 分页结果只属于发起请求时的项目和筛选条件，跨页保留已加载的条目。
export function useDirectoryPage(source: () => DirectoryFilter | undefined, lazy = false) {
  const filter = computed(source)
  let disposed = false
  onScopeDispose(() => {
    disposed = true
  })
  const items = shallowRef<Entry[]>([])
  const total = ref(0),
    busy = ref(false),
    failed = ref(false),
    started = ref(false)
  async function more() {
    const current = filter.value
    if (!current || busy.value) return
    busy.value = started.value = true
    failed.value = false
    try {
      const page = await directory(current, 'page', items.value.length)
      if (disposed || filter.value !== current) return
      total.value = page.total
      const existing = new Set(items.value.map((i) => i.id))
      const added = page.items.filter((i) => !existing.has(i.id))
      if (added.length !== page.items.length || (!added.length && items.value.length < page.total)) {
        items.value = []
        throw Error('目录已变化，请重新加载。')
      }
      items.value = items.value.concat(added)
    } catch (e) {
      if (!disposed && filter.value === current) {
        failed.value = true
        showError(e)
      }
    } finally {
      if (filter.value === current) busy.value = false
    }
  }
  watch(
    filter,
    (value, _, cleanup) => {
      items.value = []
      total.value = 0
      busy.value = failed.value = started.value = false
      if (!value || lazy) return
      const timer = setTimeout(more, value.search ? 220 : 0)
      cleanup(() => clearTimeout(timer))
    },
    { immediate: true },
  )
  async function allIds() {
    const current = filter.value
    if (!current) return
    const result = await directory(current, 'ids')
    if (!disposed && filter.value === current) return result.ids
  }
  return { filter, items, total, busy, failed, started, more, allIds }
}
