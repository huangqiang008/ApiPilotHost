import { createMemoryHistory, createRouter } from 'vue-router'
import Overview from '../views/Overview.vue'
import Apis from '../views/Apis.vue'
import Plans from '../views/Plans.vue'
import Reports from '../views/Reports.vue'
import Settings from '../views/Settings.vue'
import Mcp from '../views/Mcp.vue'

// 保持原有入口行为，刷新回到总览，草稿和项目选择不写进 URL。
export const router = createRouter({
  history: createMemoryHistory(),
  routes: [
    { path: '/', name: 'overview', component: Overview },
    { path: '/apis', name: 'apis', component: Apis },
    { path: '/plans', name: 'plans', component: Plans },
    { path: '/runs', name: 'runs', component: Reports },
    { path: '/mcp', name: 'mcp', component: Mcp },
    { path: '/settings', name: 'settings', component: Settings },
  ],
})
