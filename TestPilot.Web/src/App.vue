<script setup lang="ts">
import { getSession, signOut } from './api/access'
import { onMounted, ref, computed } from 'vue'
import { useWorkbench } from './stores/workbench'
import { ElButton, ElConfigProvider } from 'element-plus'
import zhCn from 'element-plus/es/locale/lang/zh-cn'
import WorkspaceLayout from './layouts/WorkspaceLayout.vue'
import Progress from './components/Progress.vue'
import Cleanup from './views/Cleanup.vue'

const wb = useWorkbench()
const username = ref('')
const loadError = ref(false)
const ready = computed(() => !!username.value && !!wb.project)
async function start() {
  loadError.value = false
  try {
    const session = await getSession()
    if (!session.authenticated || !session.username) return location.replace('/login.html')
    username.value = session.username
    await wb.refresh()
  } catch (error) {
    loadError.value = true
    throw error
  }
}
async function logout() {
  await signOut()
  location.replace('/login.html')
}
onMounted(start)
</script>
<template>
  <el-config-provider :locale="zhCn">
    <RouterView v-if="ready" v-slot="{ Component }">
      <WorkspaceLayout :username="username" @logout="logout" v-slot="{ tab }">
        <!-- 标签切换保留草稿，关闭标签或重建面板时释放对应实例。 -->
        <KeepAlive>
          <component v-if="wb.view === tab.view" :is="tab.panel === 'cleanup' ? Cleanup : Component" />
        </KeepAlive>
      </WorkspaceLayout>
    </RouterView>
    <section v-else class="empty" role="status">
      <template v-if="loadError">
        工作台加载失败。
        <el-button @click="start">重新加载</el-button>
      </template>
      <template v-else>正在读取工作区…</template>
    </section>
    <Progress v-if="wb.monitorId" :key="wb.monitorId" :id="wb.monitorId" />
  </el-config-provider>
</template>
