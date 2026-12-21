// 独立 SQLite 项目与本机回显服务，覆盖网页调试和请求边界。
const assert = require('node:assert/strict')
const { createHash, createHmac } = require('node:crypto')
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
api('get', '/YunKu/OpenApi/Items', '签名接口', [
  param('timeStampData', 'header', 'integer'),
  param('ApiKeyData', 'header'),
])
api('get', '/YunKu/OpenApi/Common/Health/', '健康检查')
api('post', '/YunKu/OpenApi/Login', '测试账号登录', [param('Token', 'header'), param('X-Proof', 'header')], 'application/json', {
  type: 'object', required: ['username', 'password'],
  properties: { username: { type: 'string' }, password: { type: 'string' } },
})
api('get', '/private', '获取当前用户', [param('token', 'header'), param('X-Proof', 'header')])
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
  if (req.url === '/YunKu/OpenApi/Login') {
    const account = JSON.parse(Buffer.concat(chunks))
    const ok = !req.headers.token && req.headers['x-proof'] && account.password === 'fixture-pass'
    return res.end(JSON.stringify({ code: ok ? 200 : 400, data: { token: 'issued-' + account.username } }))
  }
  res.end(JSON.stringify({ id: calls.length, message: '已收到请求', data: { token: 'private-value', echo: req.headers.apikeydata } }))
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
    const updateSigning = (rev, baseUrl, signing) =>
      page.request.put(apiBase + 'environments/' + envId + '?projectId=local&revision=' + rev, {
        data: { name: '隔离测试环境', baseUrl, signing },
      })
    for (const signing of [
      { enabled: true, pathPrefix: '/' },
      { enabled: true, pathPrefix: '/%2e%2e', secret: 'test-only' },
    ]) {
      assert.equal((await updateSigning(current.environmentRevision, envUrl, signing)).status(), 400)
    }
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
      const group = page.locator('.api-controller-group .el-collapse-item__header')
      await group.waitFor()
      if ((await group.getAttribute('aria-expanded')) !== 'true') await group.click()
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
      await click('nav [data-view="settings"]')
      const secret = 'test-only-签名-key'
      const toggle = page.locator('.el-switch').filter({ has: page.locator('#env-signing') })
      assert.ok((await toggle.locator('.el-switch__core').boundingBox()).width >= 30)
      await toggle.click()
      assert.equal(await page.locator('#env-signing-prefix').inputValue(), '/')
      await page.getByRole('button', { name: '云库示例' }).click()
      assert.equal(await page.locator('#env-signing-prefix').inputValue(), '/YunKu/OpenApi')
      await page.locator('#env-signing-secret').fill(secret)
      async function saveEnvironment() {
        const response = page.waitForResponse((r) => r.url().includes('/environments/') && r.request().method() === 'PUT')
        await click('#save-environment')
        const saved = await response
        assert.equal(saved.status(), 200)
        assert.ok(!JSON.stringify(await saved.json()).includes(secret))
        await page.locator('#save-environment:not([disabled])').waitFor()
      }
      await saveEnvironment()
      assert.equal(await page.locator('#env-signing-secret').inputValue(), '')
      const signed = await workspace()
      assert.ok(!JSON.stringify(signed).includes(secret))
      assert.equal(signed.environments[0].signing.pathPrefix, '/YunKu/OpenApi')
      assert.ok(!signed.environments[1].signing)
      const changed = await updateSigning(signed.environmentRevision, 'http://other.invalid', {
        enabled: true,
        pathPrefix: '/YunKu/OpenApi',
      })
      assert.equal(changed.status(), 400)
      assert.equal((await workspace()).environmentRevision, signed.environmentRevision)
      await saveEnvironment()
      await click('nav [data-view="apis"]')
      await open('GET:/YunKu/OpenApi/Items')
      await choose(page.locator('#debug-environment'), /隔离测试环境/)
      await page.getByRole('tab', { name: '请求头' }).click()
      await page.getByText(/动态签名自动生成 timeStampData、apiKeyData/).waitFor()
      assert.equal(await field('headers.ApiKeyData').count(), 0)
      const { headers } = await send()
      assert.ok(Math.abs(Math.floor(Date.now() / 1000) - Number(headers.timestampdata)) < 5)
      const expected = createHash('md5').update(secret + headers.timestampdata).digest('hex').slice(8, 24)
      assert.equal(headers.apikeydata, expected)
      assert.ok(!(await result.innerText()).includes(expected))
      await choose(page.locator('#debug-environment'), /备用环境/)
      await field('headers.ApiKeyData').waitFor()
      await choose(page.locator('#debug-environment'), /隔离测试环境/)
      await open('GET:/YunKu/OpenApi/Common/Health/')
      const health = await send()
      assert.ok(!health.headers.timestampdata && !health.headers.apikeydata)
      await click('nav [data-view="settings"]')
      const custom = `const text = [request.method, request.path, request.body, request.headers.token || '-', nonce].join('|')
return { 'X-Trace': nonce, 'X-Proof': hmacSha256(secret, text), 'X-Clock': timestamp }`
      const callCount = calls.length
      await page.locator('#env-signing-script').fill(custom)
      await page.locator('#env-signing-prefix').fill('/')
      await click('#env-signing-test')
      await page.locator('#env-signing-preview').waitFor()
      assert.deepEqual(await page.locator('#env-signing-preview dt').allTextContents(), ['X-Trace', 'X-Proof', 'X-Clock'])
      if (process.env.TESTPILOT_SIGNING_SCREENSHOT)
        await page.locator('.signing').screenshot({ path: process.env.TESTPILOT_SIGNING_SCREENSHOT })
      assert.equal(calls.length, callCount)
      await choose(page.locator('#env-auth-mode'), '自动登录获取 Token')
      await choose(page.locator('#env-login-api'), /测试账号登录/)
      await click('.el-select__wrapper:has(#env-exempt)')
      await page.getByRole('option', { name: /健康检查/ }).click()
      await page.keyboard.press('Escape')
      await page.locator('#env-success-path').fill('$.code')
      await page.locator('#env-success-value').fill('200')
      const fillLogin = async (container, user) => {
        await container.locator('[data-login-field="body.username"]').fill(user)
        await container.locator('[data-login-field="body.password"]').fill('fixture-pass')
      }
      await fillLogin(page, 'first-user')
      assert.equal(await page.locator('[data-login-field="headers.Token"]').count(), 0)
      assert.equal(await page.locator('[data-login-field="headers.X-Proof"]').count(), 0)
      await page.getByRole('button', { name: '测试登录', exact: true }).click()
      await page.getByRole('button', { name: '确认登录' }).click()
      await page.getByText('登录成功，已提取 Token。').waitFor()
      assert.ok(!(await workspace()).environments[0].authentication)
      await click('#add-role-credential')
      const role = page.locator('.role-credential').first()
      await role.locator('[data-role="role"]').fill('采购员')
      await choose(role.getByRole('combobox'), '自动登录')
      await fillLogin(role, 'other-user')
      await saveEnvironment()
      await saveEnvironment()
      const publicData = await workspace()
      assert.deepEqual(publicData.environments[0].signing.headerNames, ['X-Trace', 'X-Proof', 'X-Clock'])
      assert.equal(await page.locator('#env-signing-script').inputValue(), custom)
      assert.doesNotMatch(JSON.stringify(publicData), /fixture-pass|first-user|other-user|issued-/)
      assert.deepEqual(publicData.environments[0].authentication.login.roles, ['', '采购员'])
      await click('nav [data-view="apis"]')
      await open('GET:/private')
      const beforeLogin = calls.length
      const sendLogin = async (expected) => {
        const done = page.waitForResponse((r) => r.url().endsWith('/apis/debug'))
        await click('#debug-send')
        assert.equal((await (await done).json()).statusCode, 200)
        assert.equal(calls.at(-1).headers.token, expected)
        await page.locator('#debug-send:not([disabled])').waitFor()
      }
      await sendLogin('issued-first-user')
      await sendLogin('issued-first-user')
      await choose(page.locator('#debug-role'), '采购员')
      await sendLogin('issued-other-user')
      await open('GET:/YunKu/OpenApi/Common/Health/')
      await sendLogin(undefined)
      assert.equal(calls.slice(beforeLogin).filter((r) => r.url.endsWith('/Login')).length, 2)
      const signedCalls = calls.slice(beforeLogin, -1)
      assert.equal(new Set(signedCalls.map(r => r.headers['x-trace'])).size, signedCalls.length)
      for (const r of signedCalls) {
        const text = [r.method, r.url, r.body.toString(), r.headers.token || '-', r.headers['x-trace']].join('|')
        assert.equal(r.headers['x-proof'], createHmac('sha256', secret).update(text).digest('hex'))
        assert.match(r.headers['x-clock'], /^\d{10}$/)
        assert.ok(!r.headers.apikeydata && !r.headers.timestampdata)
      }
      assert.ok(!calls.at(-1).headers['x-proof'])
      await click('nav [data-view="settings"]')
      await choose(page.locator('#env-auth-mode'), '固定 Token')
      await role.locator('[data-remove-role]').click()
      await toggle.click()
      await saveEnvironment()
      assert.ok(!(await workspace()).environments[0].signing)
      const after = await workspace()
      for (const key of ['plans', 'runs', 'executions', 'latestResults'])
        assert.deepEqual(after[key], before[key])
      assert.deepEqual(errors, [])
      console.log(
        'PASS: isolated API debug, JavaScript signing preview, custom login and business headers, legacy signing, environment isolation, JSON, form, uploads and history.',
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
