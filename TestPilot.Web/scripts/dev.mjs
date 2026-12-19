import { spawn, execFileSync } from 'node:child_process'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { fileURLToPath } from 'node:url'
import { createServer, loadEnv } from 'vite'

const client = fileURLToPath(new URL('../', import.meta.url))
const repo = fileURLToPath(new URL('../../', import.meta.url))
const preview = join(repo, 'test-output', 'vue-sidecar')
const output = join(preview, 'preview-host')
const target = loadEnv('development', client).VITE_MCP_ORIGIN
const backend = new URL(target)
if (
  backend.protocol !== 'http:' ||
  backend.hostname !== '127.0.0.1' ||
  !backend.port ||
  backend.origin !== target
)
  throw Error('预览后端须使用带端口的本机 HTTP 地址')
let ownedHost

// 只有连接被拒绝才启动新进程。端口已被其他服务占用时，不能误用它或回退到演示环境。
async function hostReady() {
  let response
  try {
    response = await fetch(target + '/access/session', {
      redirect: 'error',
      signal: AbortSignal.timeout(5000),
    })
  } catch (error) {
    if (error.cause?.code === 'ECONNREFUSED') return false
    throw error
  }
  const config = response.ok && (await response.json().catch(() => null))
  if (typeof config?.setupRequired !== 'boolean' || typeof config.authenticated !== 'boolean')
    throw Error(backend.port + ' 端口没有返回 TestPilot 配置，请检查占用该端口的服务。')
  return true
}

async function startHost() {
  if (await hostReady()) {
    console.log('复用已运行的 TestPilot 后端，使用该服务的工作区', target)
    return
  }
  console.log('正在构建 TestPilot 隔离预览后端（SQLite）', target)
  execFileSync('dotnet', ['build', 'TestPilot.Api/TestPilot.Api.csproj', '-o', output, '-v:q'], {
    cwd: repo,
    stdio: 'inherit',
  })
  // 与 Start-Preview.ps1 使用同一份预览数据。开发时由 Vite 提供页面，无需提前打包。
  const webRoot = join(client, 'dist')
  mkdirSync(webRoot, { recursive: true })
  ownedHost = spawn(
    'dotnet',
    [
      join(output, 'TestPilot.Api.dll'),
      '--contentRoot',
      join(repo, 'TestPilot.Api'),
      '--webroot',
      webRoot,
      '--ListenAddress',
      '127.0.0.1',
      '--Port',
      backend.port,
      // 预览库和附件必须共用预览目录，不能继承正式工作区的数据库连接。
      '--Database:Provider',
      'Sqlite',
      '--Database:ConnectionString',
      'Pooling=False',
      '--Database:AutoCreateTables',
      'true',
      '--OpenApiPath',
      join(repo, 'docs', 'api', 'openapi.json'),
    ],
    {
      cwd: repo,
      env: { ...process.env, TESTPILOT_DATA_DIR: join(preview, 'preview-data') },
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
