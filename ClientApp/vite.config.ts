import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { fileURLToPath } from 'node:url'

// 预览只连接隔离端口，保留请求 Host 和 Origin，沿用后端同源校验。
const target = 'http://127.0.0.1:17882'
const proxy = { '/api': target, '/access': target }
export default defineConfig({
  plugins: [vue()],
  server: { host: '127.0.0.1', port: 5173, strictPort: true, proxy },
  preview: { host: '127.0.0.1', port: 4173, strictPort: true, proxy },
  build: {
    // 宿主从清单读取登录页依赖，避免将整个 assets 目录开放给未登录用户。
    manifest: true,
    rolldownOptions: {
      input: {
        app: fileURLToPath(new URL('./index.html', import.meta.url)),
        login: fileURLToPath(new URL('./login.html', import.meta.url)),
      },
      output: { entryFileNames: 'js/[name].js' },
    },
  },
})
