// 独立 SQLite 项目与本机回显服务，覆盖网页调试和请求边界。
const assert = require('node:assert/strict')
const fs = require('node:fs')
const net = require('node:net')
const http = require('node:http')
const path = require('node:path')
const { spawn } = require('node:child_process')
const { chromium } = require(process.env.PLAYWRIGHT_PATH || 'playwright')
const root = path.resolve(__dirname, '..')
const state = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'testpilot-debug-'))
const spec = path.join(state, 'openapi.json')
const paths = {}
function api(method, route, summary, parameters = [], media, schema) {
  const op = { tags: ['Orders'], summary, parameters, responses: { 200: { description: 'OK' } } }
  if (media) op.requestBody = { required: true, content: { [media]: { schema } } }
  paths[route] = { [method]: op }
}
const param = (name, where, type = 'string') => ({ name, in: where, required: true, schema: { type } })
api('get', '/orders/{id}', '查询订单', [
  param('id', 'path'),
  param('keyword', 'query'),
  param('Token', 'header'),
])
api('post', '/orders', '创建订单', [], 'application/json', { $ref: '#/components/schemas/Order' })
api('post', '/upload', '上传附件', [], 'multipart/form-data', {
  type: 'object',
  required: ['file'],
  properties: { file: { type: 'string', format: 'binary' } },
})
api('post', '/form', '提交表单', [], 'application/x-www-form-urlencoded', {
  type: 'object',
  properties: { title: { type: 'string' } },
})
api('post', '/stream', '上传文件流', [], 'application/octet-stream', { type: 'string', format: 'binary' })
const Order = {
  type: 'object',
  required: ['name', 'count'],
  properties: {
    name: { type: 'string', description: '商品名称' },
    count: { type: 'integer', description: '购买数量' },
    details: { type: 'object', description: '附加信息' },
  },
}
fs.writeFileSync(spec, JSON.stringify({ openapi: '3.0.1', paths, components: { schemas: { Order } } }))
const calls = []
const fixture = http.createServer(async (req, res) => {
  const chunks = []
  for await (const chunk of req) chunks.push(chunk)
  calls.push({ url: req.url, headers: req.headers, method: req.method, body: Buffer.concat(chunks) })
  res.writeHead(req.url.includes('missing') ? 404 : 200, { 'content-type': 'application/json' })
  res.end(JSON.stringify({ id: calls.length, message: '已收到请求', data: { token: 'private-value' } }))
})
async function run() {
  const server = net.createServer()
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve))
  const port = server.address().port
  await new Promise((resolve) => server.close(resolve))
  const base = 'http://127.0.0.1:' + port
  const host = spawn(
    'dotnet',
    [
      process.env.TESTPILOT_HOST_DLL ||
        path.join(root, 'TestPilot.Api/bin/Web/Debug/net10.0/TestPilot.Api.dll'),
      '--contentRoot',
      path.join(root, 'TestPilot.Api'),
      '--Port',
      String(port),
      '--webroot',
      process.env.TESTPILOT_TEST_WEBROOT || path.join(root, 'TestPilot.Web/dist'),
    ],
    {
      cwd: root,
      windowsHide: true,
      stdio: ['ignore', 'pipe', 'pipe'],
      env: {
        ...process.env,
        Database__Provider: 'Sqlite',
        Database__ConnectionString: 'Pooling=False',
        Database__AutoCreateTables: 'true',
        TESTPILOT_DATA_DIR: state,
        TESTPILOT_ACCESS_PASSWORD: 'test-workbench-only',
        OpenApiPath: spec,
        ListenAddress: '127.0.0.1',
      },
    },
  )
  let browser,
    log = ''
  for (const stream of [host.stdout, host.stderr])
    stream.on('data', (data) => {
      log += data
    })
  try {
    for (let i = 0; i < 120; i++) {
      if (host.exitCode !== null) throw Error('Local host exited')
      try {
        if ((await fetch(base + '/access/session')).ok) break
      } catch {}
      await new Promise((resolve) => setTimeout(resolve, 100))
    }
    browser = await chromium.launch({
      executablePath:
        process.env.TESTPILOT_BROWSER || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
      headless: true,
    })
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } })
    page.setDefaultTimeout(8000)

    const errors = []
    page.on('pageerror', (e) => errors.push(e.message))
    page.on('response', async (r) => {
      if (r.status() >= 400) errors.push(r.status() + ' ' + r.url())
    })
    await new Promise((resolve) => fixture.listen(0, '127.0.0.1', resolve))
    const apiBase = base + '/api/testpilot/'
    const workspace = async () => (await page.request.get(apiBase + 'workspace?projectId=local')).json()
    const login = await page.request.post(base + '/access/login', {
      data: { username: 'admin', password: 'test-workbench-only' },
    })
    assert.equal(login.status(), 200)
    const before = await workspace()
    const envId = before.environments[0].id
    const envUrl = 'http://127.0.0.1:' + fixture.address().port
    const saved = await page.request.put(
      apiBase + 'environments/' + envId + '?projectId=local&revision=' + before.environmentRevision,
      { data: { name: '隔离测试环境', baseUrl: envUrl, headers: { token: 'fixture-only' } } },
    )
    assert.ok(saved.ok(), await saved.text())
    const second = await page.request.put(
      apiBase + 'environments/secondary?projectId=local&revision=' + (await workspace()).environmentRevision,
      { data: { name: '备用环境', baseUrl: envUrl, headers: { token: 'secondary-only' } } },
    )
    assert.ok(second.ok(), await second.text())
    const current = await workspace()
    const data = {
      projectId: 'local',
      environmentRevision: current.environmentRevision,
      environmentId: envId,
      apiId: 'GET:/orders/{id}',
      input: { path: { id: '1' }, query: { keyword: 'q' } },
    }
    for (const [patch, status] of [
      [{ environmentRevision: before.environmentRevision }, 409],
      [{ projectId: 'absent' }, 404],
      [{ apiId: 'GET:/unknown' }, 404],
      [{ environmentId: 'absent' }, 404],
      [{ url: envUrl }, 400],
      [{ input: { ...data.input, headers: { Host: 'other' } } }, 400],
    ])
      assert.equal(
        (await page.request.post(apiBase + 'apis/debug', { data: { ...data, ...patch } })).status(),
        status,
      )
    assert.equal(calls.length, 0)
    const created = await page.request.post(apiBase + 'projects', { data: { name: '空项目' } })
    assert.ok(created.ok())
    await page.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: base })
    await page.goto(base)
    await page.locator('nav [data-view="apis"]').click()
    const click = (selector) => page.locator(selector).click()
    async function open(id) {
      const entry = page.locator('[data-api="' + id + '"]')
      if (!(await entry.isVisible())) await click('.api-controller-group .el-collapse-item__header')
      await entry.click()
      await page
        .locator('#main .route code')
        .getByText(id.slice(id.indexOf(':') + 1), { exact: true })
        .waitFor()
      await click('#toggle-api-debug')
      await page.locator('#debug-send').waitFor()
    }
    const field = (key) => page.locator('[data-debug-field="' + key + '"] input').first()
    const result = page.locator('#debug-result')
    async function send(write = false, expectedToken = 'fixture-only') {
      const n = calls.length + 1
      await click('#debug-send')
      if (write) {
        await page.getByRole('button', { name: '确认发送' }).click()
        await page.locator('.el-message-box').waitFor({ state: 'hidden' })
      }
      await result
        .locator('pre')
        .filter({ hasText: '"id": ' + n })
        .waitFor()
      assert.equal(calls.length, n)
      assert.equal(calls.at(-1).headers.token, expectedToken)
      assert.ok(!(await result.innerText()).includes('private-value'))
      return calls.at(-1)
    }
    try {
      await page.locator('.api-controller-group').waitFor()
      await open(data.apiId)
      await click('#debug-send')
      await page.getByText('请填写必填项 id', { exact: true }).waitFor()
      await field('path.id').fill('42')
      await field('query.keyword').fill('中文 + &')
      await click('#toggle-api-debug')
      await click('#toggle-api-debug')
      assert.equal(await field('path.id').inputValue(), '42')
      await page.getByRole('tab', { name: '请求头' }).click()
      assert.equal(await field('headers.Token').inputValue(), '')
      await page.getByText('添加请求头').click()
      await page.getByPlaceholder('请求头名称').fill('X-Trace')
      await page.getByPlaceholder('本次请求值').fill('abc')
      const get = await send()
      assert.equal(get.headers['x-trace'], 'abc')
      assert.equal(new URL(get.url, envUrl).searchParams.get('keyword'), '中文 + &')
      assert.match(get.url, /^\/orders\/42\?/)
      await page.getByRole('tab', { name: '请求参数' }).click()
      await field('path.id').fill('missing')
      await send()
      await result.getByText('HTTP 404', { exact: true }).waitFor()
      await open('POST:/orders')
      await field('body.name').fill('螺钉')
      await field('body.count').fill('bad')
      await click('#debug-send')
      await page.getByText('请检查标记的字段。', { exact: true }).waitFor()
      await field('body.count').fill('3')
      await click('#debug-send')
      await page.locator('.el-message-box').getByText('取消').click()
      assert.equal(calls.length, 2)
      const post = await send(true)
      assert.equal(post.method, 'POST')
      assert.deepEqual(JSON.parse(post.body), { name: '螺钉', count: 3 })
      for (const width of [1360, 390]) {
        await page.setViewportSize({ width, height: width === 390 ? 850 : 1060 })
        assert.ok(await page.locator('#main').evaluate((el) => el.scrollWidth <= el.clientWidth))
        if (process.env.TESTPILOT_DEBUG_PREVIEW)
          await page.screenshot({
            path: path.join(process.env.TESTPILOT_DEBUG_PREVIEW, 'debug-' + width + '.png'),
          })
      }
      await page.setViewportSize({ width: 1360, height: 850 })
      await page.getByText('编辑 JSON', { exact: true }).click()
      assert.equal(JSON.parse(await page.locator('#debug-body').inputValue()).count, 3)
      await page.locator('#debug-body').fill('{"count":0,"name":"螺栓","details":{"ok":false}}')
      assert.deepEqual(JSON.parse((await send(true)).body), {
        count: 0,
        name: '螺栓',
        details: { ok: false },
      })
      await page.getByText('切换到表单', { exact: true }).click()
      assert.equal(await field('body.count').inputValue(), '0')
      await open('POST:/form')
      await field('body.title').fill('中文 &')
      assert.equal(new URLSearchParams((await send(true)).body.toString()).get('title'), '中文 &')
      const buffer = Buffer.alloc(400000, 65)
      for (const route of ['upload', 'stream']) {
        await open('POST:/' + route)
        await page
          .locator('.api-debug input[type=file]')
          .setInputFiles({ name: 'demo.bin', mimeType: 'application/octet-stream', buffer })
        await page
          .locator('.api-debug')
          .getByText(/demo.bin/)
          .waitFor()
        const file = await send(true)
        if (route === 'stream') assert.ok(file.body.equals(buffer))
        else {
          assert.match(file.headers['content-type'], /^multipart\/form-data/)
          assert.ok(file.body.includes('demo.bin') && file.body.includes(buffer))
        }
      }
      await open(data.apiId)
      await result.getByText('HTTP 404', { exact: true }).waitFor()
      const { choose } = require('./element-controls.cjs')
      await choose(result.getByRole('combobox'), /隔离测试环境 · 200/)
      await result.getByText('复制响应', { exact: true }).click()
      await page.getByText('已复制响应内容', { exact: true }).waitFor()
      const copied = JSON.parse(await page.evaluate(() => navigator.clipboard.readText()))
      assert.equal(copied.id, 1)
      assert.equal(copied.data.token, '***')
      await choose(page.locator('#debug-environment'), /备用环境/)
      await field('path.id').fill('43')
      await field('query.keyword').fill('second')
      await send(false, 'secondary-only')
      await result.getByText('清空', { exact: true }).click()
      assert.equal(await result.locator('pre').count(), 0)
      await open('POST:/orders')
      await result.locator('pre').waitFor()
      await choose(page.locator('#project-picker'), '空项目')
      await page.locator('#main .el-empty').waitFor()
      await choose(page.locator('#project-picker'), '默认项目')
      await page.locator('.api-controller-group').waitFor()
      await open('POST:/orders')
      assert.equal(await result.locator('pre').count(), 0)
      const after = await workspace()
      for (const key of ['plans', 'runs', 'executions', 'latestResults'])
        assert.deepEqual(after[key], before[key])
      assert.deepEqual(errors, [])
      console.log(
        'PASS: isolated API debug, environment headers, JSON, form, uploads, history and project guard.',
      )
    } catch (e) {
      console.error(errors, (await page.locator('body').innerText()).slice(-850))
      throw e
    }
  } catch (e) {
    console.error(log.slice(-900))
    throw e
  } finally {
    fixture.close()
    await browser?.close()
    host.kill()
  }
}
run().catch((e) => {
  console.error(e)
  process.exitCode = 1
})
