import { defineConfig, loadEnv } from 'vite'
import vue from '@vitejs/plugin-vue'
import { fileURLToPath } from 'node:url'

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, fileURLToPath(new URL('.', import.meta.url)))
  const target = env.VITE_MCP_ORIGIN || 'http://127.0.0.1:17881'
  // Vite 的字符串代理会改写 Host，导致后端同源校验与浏览器的 Origin 不匹配。
  const proxy = {
    '/api': { target, changeOrigin: false },
    '/access': { target, changeOrigin: false },
  }
  return {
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
  }
})
