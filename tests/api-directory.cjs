// 使用独立 SQLite 工作区和本地 OpenAPI 数据验证接口目录，不访问业务服务。
const assert = require('node:assert/strict')
const { choose, selectedText } = require('./element-controls.cjs')
const fs = require('node:fs')
const net = require('node:net')
const path = require('node:path')
const { spawn } = require('node:child_process')
const { chromium } = require(process.env.PLAYWRIGHT_PATH || 'playwright')
const root = path.resolve(__dirname, '..')
const state = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'testpilot-api-pages-'))
const paths = {}
for (let i = 0; i < 55; i++) {
  paths['/api/v1/Orders/' + String(i).padStart(2, '0')] = {
    get: {
      tags: [i === 0 ? 'Controllers' : 'Orders'],
      summary: '订单' + String(i).padStart(2, '0'),
      description: i === 52 ? '后续页_%说明' : '查询订单',
      responses: { 200: { description: '成功' } },
    },
  }
}
paths['/api/v1/Orders/54'].get.description = '按订单编号查询订单详情，包含商品明细及配送信息。'.repeat(12)
paths['/api/v1/Orders/53'].get.description = '按订单编号查询订单详情，包含商品明细及配送信息。\n订单不存在时返回空结果。'
paths['/other'] = {
  post: {
    tags: ['Other'],
    summary: '上传文件（流式上传，内存占用恒定低）',
    requestBody: { content: { 'multipart/form-data': { schema: {
      type: 'object', required: ['file'], properties: { file: { type: 'string', format: 'binary' } },
    } } } },
    responses: { 200: { description: 'OK', content: { 'application/json': { schema: {
      type: 'object', properties: { status: { type: 'object', properties: { code: { type: 'integer' } } } },
    } } } } },
  },
}
const spec = path.join(state, 'openapi.json')
fs.writeFileSync(spec, JSON.stringify({ openapi: '3.0.1', paths }))
async function run() {
  const server = net.createServer()
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve))
  const port = server.address().port
  await new Promise(resolve => server.close(resolve))
  const base = 'http://127.0.0.1:' + port
  const host = spawn('dotnet', [
    process.env.TESTPILOT_HOST_DLL || path.join(root, 'TestPilot.Api/bin/Web/Debug/net10.0/TestPilot.Api.dll'),
    '--contentRoot', path.join(root, 'TestPilot.Api'), '--Port', String(port),
    '--webroot', process.env.TESTPILOT_TEST_WEBROOT || path.join(root, 'TestPilot.Web/dist'),
  ], {
    cwd: root, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'],
    env: { ...process.env, Database__Provider: 'Sqlite', Database__ConnectionString: 'Pooling=False',
      Database__AutoCreateTables: 'true', TESTPILOT_DATA_DIR: state, TESTPILOT_ACCESS_PASSWORD: 'test-workbench-only',
      OpenApiPath: spec, ListenAddress: '127.0.0.1' },
  })
  let browser, log = ''
  for (const stream of [host.stdout, host.stderr]) stream.on('data', data => { log += data })
  try {
    for (let i = 0; i < 120; i++) {
      if (host.exitCode !== null) throw Error('Local host exited')
      try { if ((await fetch(base + '/access/session')).ok) break } catch {}
      await new Promise(resolve => setTimeout(resolve, 100))
    }
    browser = await chromium.launch({ executablePath: process.env.TESTPILOT_BROWSER || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', headless: true })
    const context = await browser.newContext({ viewport: { width: 1440, height: 900 } })
    const page = await context.newPage()
    page.setDefaultTimeout(8000)
    const errors = [], pages = []
    page.on('pageerror', e => errors.push(e.message))
    page.on('response', response => {
      const u = new URL(response.url())
      if (u.pathname.endsWith('/directory') && u.searchParams.get('mode') === 'page')
        pages.push(Number(u.searchParams.get('offset')))
      if (response.status() >= 400 && u.pathname.includes('/api/')) errors.push(response.status() + ' ' + u.pathname)
    })
    const login = await page.request.post(base + '/access/login', { data: { username: 'admin', password: 'test-workbench-only' } })
    assert.equal(login.status(), 200)
    const compact = page.waitForResponse(r => r.url().includes('workspace?compact=true'))
    await page.goto(base)
    assert.deepEqual((await (await compact).json()).apis, [])
    await page.locator('nav [data-view="apis"]').click()
    const group = page.locator('.api-controller-group').filter({ hasText: 'Orders (55)' })
    await group.waitFor()
    await page.locator('#main .route').waitFor()
    assert.equal(await page.locator('[data-api]').count(), 0)
    await group.locator('.el-collapse-item__header').click()
    const entries = group.locator('[data-api]')
    for (const count of [20, 40, 55]) {
      if (count > 20) await group.locator('.directory-more').click()
      await entries.nth(count - 1).waitFor()
      assert.equal(await entries.count(), count)
    }
    assert.deepEqual(pages, [0, 20, 40])
    assert.equal(await group.locator('.directory-more').count(), 0)
    assert.equal(await entries.evaluateAll(rows => new Set(rows.map(r => r.dataset.api)).size), 55)
    await entries.nth(54).click()
    await page.locator('#main .route').getByText('/api/v1/Orders/54', { exact: true }).waitFor()
    const description = page.locator('#api-description')
    const toggle = page.locator('button[aria-controls="api-description"]')
    const visibleLines = () => description.evaluate(el =>
      Math.round(el.clientHeight / parseFloat(getComputedStyle(el).lineHeight)))
    await toggle.waitFor()
    assert.equal(await toggle.innerText(), '展开')
    assert.equal(await visibleLines(), 2)
    await toggle.click()
    assert.equal(await toggle.innerText(), '收起')
    assert.ok(await visibleLines() > 2)
    await toggle.click()
    assert.equal(await visibleLines(), 2)
    await entries.nth(53).click()
    await page.locator('#main .route').getByText('/api/v1/Orders/53', { exact: true }).waitFor()
    assert.equal(await visibleLines(), 2)
    assert.equal(await toggle.count(), 0)
    await page.setViewportSize({ width: 320, height: 844 })
    await toggle.waitFor()
    await toggle.click()
    assert.ok(await visibleLines() > 2)
    await page.setViewportSize({ width: 1440, height: 900 })
    await toggle.waitFor({ state: 'hidden' })
    const search = page.locator('#search')
    await search.fill('上传文件')
    await page.locator('[data-api="POST:/other"]').click()
    await page.getByText('binary', { exact: true }).waitFor()
    const file = page.getByRole('row').filter({ hasText: 'file' })
    assert.match(await file.innerText(), /必填/)
    await page.getByRole('tab', { name: /请求参数/ }).click()
    await page.getByText('没有显式声明的参数。').waitFor()
    await page.getByRole('tab', { name: /请求体/ }).click()
    await page.getByRole('button', { name: '展开status' }).click()
    await page.getByText('code', { exact: true }).waitFor()
    await page.setViewportSize({ width: 1380, height: 490 })
    await page.locator('#main').evaluate(el => { el.scrollTop = 200 })
    const left = await page.locator('.directory-header').boundingBox()
    const right = await page.locator('#main .detail-header').boundingBox()
    assert.ok(await page.locator('#main').evaluate(el => el.scrollTop > 0))
    assert.equal(left.y, right.y)
    assert.equal(left.height, right.height)
    await page.setViewportSize({ width: 390, height: 844 })
    assert.ok(await page.locator('#main').evaluate(el => el.scrollWidth <= el.clientWidth))
    await page.locator('#toggle-list').click()
    await page.locator('.directory-drawer #search').waitFor()
    await page.keyboard.press('Escape')
    await page.locator('.directory-drawer').waitFor({ state: 'hidden' })
    await page.setViewportSize({ width: 1440, height: 900 })
    await search.fill('后续页_%')
    await page.locator('.api-controller-group').filter({ hasText: 'Orders (1)' }).locator('[data-api]').click()
    await page.locator('#main .route').getByText('/api/v1/Orders/52', { exact: true }).waitFor()
    await search.fill('无匹配结果')
    await page.getByText('没有匹配的接口。', { exact: true }).waitFor()
    await search.fill('Orders')
    await group.locator('[data-api]').first().waitFor()
    await page.locator('#directory-actions').click()
    await page.locator('#cleanup-apis').click()
    await page.locator('[data-cleanup-id]').nth(19).waitFor()
    assert.equal(await page.locator('[data-cleanup-id]').count(), 20)
    await page.locator('#select-cleanup').click()
    await page.getByText('已选 55 条', { exact: true }).waitFor()
    await page.locator('#cleanup-more').click()
    await page.locator('[data-cleanup-id]').nth(39).waitFor()
    assert.equal(await page.locator('[data-cleanup-id].is-checked').count(), 40)
    await search.fill('后续页_%')
    await page.getByText('已选 0 条', { exact: true }).waitFor()
    await page.locator('[data-cleanup-id="GET:/api/v1/Orders/52"]').waitFor()
    await page.locator('#refresh').click()
    await page.locator('#main .route').getByText('/api/v1/Orders/00', { exact: true }).waitFor()
    assert.equal(await search.inputValue(), '')
    const original = await selectedText(page.locator('#project-picker'))
    const created = await page.request.post(base + '/api/testpilot/projects', { data: { name: '空项目' } })
    assert.ok(created.ok())
    await page.locator('#refresh').click()
    await page.locator('#refresh:not([disabled])').waitFor()
    assert.equal(await selectedText(page.locator('#project-picker')), original)
    await choose(page.locator('#project-picker'), '空项目')
    await page.getByText('让智能体通过MCP扫描接口。', { exact: true }).waitFor()
    await page.locator('#main .el-empty').waitFor()
    assert.equal(await page.locator('[data-api]').count(), 0)
    assert.equal(await page.locator('#detail-actions').count(), 0)
    await require('./project-isolation.cjs')(page, base, (await created.json()).id, original)
    await page.locator('nav [data-view="apis"]').click()
    await choose(page.locator('#project-picker'), original)
    await group.waitFor()
    await page.locator('#main .route').getByText('/api/v1/Orders/00', { exact: true }).waitFor()
    assert.deepEqual(errors, [])
    console.log('PASS: API directory 20 + 20 + 15, detail, literal search and cleanup selection across pages.')
  } catch (e) {
    console.error(log.slice(-1250))
    throw e
  } finally {
    await browser?.close()
    host.kill()
  }
}
run().catch(e => { console.error(e); process.exitCode = 1 })
