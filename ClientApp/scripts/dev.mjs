import { spawn, execFileSync } from 'node:child_process'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { fileURLToPath } from 'node:url'
import { createServer } from 'vite'

const client = fileURLToPath(new URL('../', import.meta.url))
const repo = fileURLToPath(new URL('../../', import.meta.url))
const preview = join(repo, 'test-output', 'vue-sidecar')
const output = join(preview, 'preview-host')
const target = 'http://127.0.0.1:17882'
let ownedHost

// 只有连接被拒绝才启动新进程。端口已被其他服务占用时，不能误用它或回退到演示环境。
async function hostReady() {
  let response
  try {
    response = await fetch(target + '/api/apiverify/mcp/config', {
      redirect: 'error',
      signal: AbortSignal.timeout(5000),
    })
  } catch (error) {
    if (error.cause?.code === 'ECONNREFUSED') return false
    throw error
  }
  const config = response.ok && (await response.json().catch(() => null))
  if (config?.endpoint !== '/api/apiverify/mcp' || typeof config.enabled !== 'boolean')
    throw Error('17882 端口没有返回 ApiVerify 配置，请检查占用该端口的服务。')
  return true
}

async function startHost() {
  if (await hostReady()) {
    console.log('复用已运行的 ApiVerify 预览后端', target)
    return
  }
  console.log('正在构建 ApiVerify 预览后端…')
  execFileSync('dotnet', ['build', 'ApiVerifyHost.csproj', '-o', output, '-v:q'], {
    cwd: repo,
    stdio: 'inherit',
  })
  // 与 Start-Preview.ps1 使用同一份预览数据。开发时由 Vite 提供页面，无需提前打包。
  const webRoot = join(client, 'dist')
  mkdirSync(webRoot, { recursive: true })
  ownedHost = spawn(
    'dotnet',
    [
      join(output, 'ApiVerifyHost.dll'),
      '--contentRoot',
      repo,
      '--webroot',
      webRoot,
      '--ListenAddress',
      '127.0.0.1',
      '--Port',
      '17882',
      '--OpenApiPath',
      join(repo, 'docs', 'api', 'openapi.json'),
    ],
    {
      cwd: repo,
      env: { ...process.env, APIVERIFY_DATA_DIR: join(preview, 'preview-data') },
      stdio: 'inherit',
    },
  )
  ownedHost.once('error', fail)
  ownedHost.once('exit', () => {
    if (ownedHost) fail(Error('预览后端已退出，请检查上方 .NET 日志后重新运行 npm run dev。'))
  })
  const deadline = Date.now() + 30000
  while (Date.now() < deadline) {
    if (await hostReady()) return
    await delay(250)
  }
  throw Error('预览后端未在 30 秒内就绪，请检查上方 .NET 日志。')
}

// 只结束本次启动的子进程，保留用户单独启动的预览宿主。
function stopHost() {
  const child = ownedHost
  ownedHost = undefined
  child?.kill()
}
function fail(error) {
  console.error(error.message)
  process.exit(1)
}
process.once('exit', stopHost)
process.once('SIGINT', () => process.exit(0))
process.once('SIGTERM', () => process.exit(0))

try {
  await startHost()
  const vite = await createServer({ root: client })
  await vite.listen()
  vite.printUrls()
  vite.bindCLIShortcuts({ print: true })
} catch (error) {
  fail(error)
}
