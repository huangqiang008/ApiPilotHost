// 仅用于 DirectoryChecks 创建的隔离项目。
async function check(page, requests) {
  const click = (sel) => page.locator(sel).first().click()
  const count = (selector, n) =>
    page.waitForFunction(([s, n]) => document.querySelectorAll(s).length === n, [selector, n])
  async function checkHeader() {
    const left = await page.locator('.directory-header').boundingBox()
    const right = await page.locator('#main .detail-header').boundingBox()
    assert.equal(left.y, right.y)
    assert.equal(left.height, right.height)
  }
  const pages = (kind) =>
    requests.filter(
      (p) => p.startsWith('directory?') && p.includes('mode=page') && p.includes('kind=' + kind),
    )
  await click('nav [data-view=plans]')
  await count('.plan-category-group', 36)
  assert(requests.includes('workspace?compact=true&projectId=local'))
  assert.equal(pages('plans').length, 0)
  assert(!requests.some((p) => p.split('?')[0].endsWith('/preparation')))
  await click('#expand-groups')
  await count('.plan-category-group:first-child [data-plan]', 20)
  await delay(350)
  assert(pages('plans').length < 36)
  await page.locator('.plan-category-group').last().scrollIntoViewIfNeeded()
  await page.locator('[data-plan=p89]').waitFor()
  await page.locator('#sidebar').evaluate((el) => (el.scrollTop = 0))
  await delay(200)
  const firstPages = pages('plans').length
  await click('#collapse-groups')
  await count('[data-plan]', 0)
  await click('.plan-category-group .el-collapse-item__header')
  await count('[data-plan]', 20)
  assert.equal(pages('plans').length, firstPages)
  await click('.directory-more')
  await count('[data-plan]', 40)
  await click('.directory-more')
  await count('[data-plan]', 55)
  await click('[data-plan=p52]')
  await page.getByRole('heading', { name: '查询52' }).waitFor()
  await checkHeader()
  await page.locator('#search').fill('onlyindescription')
  await count('[data-plan]', 1)
  assert(await page.locator('[data-plan=p52]').isVisible())
  await page.locator('#search').fill('')
  await count('.plan-category-group', 36)
  await click('#directory-actions')
  await click('#cleanup-plans')
  await count('[data-cleanup-id]', 20)
  await click('[data-cleanup-id=p0]')
  await click('#cleanup-more')
  await count('[data-cleanup-id]', 40)
  await click('[data-cleanup-id=p29]')
  assert.match(await page.locator('#cleanup-count').innerText(), /已选 2 条/)
  await click('#select-cleanup')
  await page.getByText('已选 90 条').waitFor()
  assert.equal(await page.locator('[data-cleanup-generation]').count(), 0)
  await click('#close-cleanup')
  await click('#generation-history')
  await click('[data-generation=gen]')
  await page.getByText('已关联计划（55）').waitFor()
  await count('[data-open-plan]', 20)
  await click('#prepare-batch')
  await count('[data-batch-plan]', 90)
  await click('#prepare-inputs')
  await count('[data-input-plan-index]', 90)
  await click('nav [data-view=runs]')
  await count('.run-category-group', 36)
  assert.equal(pages('runs').length, 0)
  await click('.run-category-group .el-collapse-item__header')
  await count('[data-run]', 20)
  await click('.directory-more')
  await count('[data-run]', 40)
  await click('.directory-more')
  await count('[data-run]', 55)
  await click('[data-run=r52]')
  await page.getByRole('heading', { name: '历史_%52' }).waitFor()
  await checkHeader()
  await page.locator('#search').fill('_%')
  await count('[data-run]', 1)
  assert.equal(await page.locator('[data-run]').getAttribute('data-run'), 'r52')
  await click('#directory-actions')
  await click('#cleanup-runs')
  await count('[data-cleanup-id]', 1)
  await click('#select-cleanup')
  await page.getByText('已选 1 条').waitFor()
  await page.locator('#search').fill('')
  await count('[data-cleanup-id]', 20)
  await page.getByText('已选 0 条').waitFor()
  await click('[data-cleanup-id=r01]')
  await click('#cleanup-more')
  await click('[data-cleanup-id=r29]')
  await page.getByText('已选 2 条').waitFor()
  await require('./element-controls.cjs').confirmClick(page, '#delete-cleanup', true, '2 条执行记录')
  await page.getByText('已删除 2 条执行记录', { exact: true }).waitFor()
  const result = await page.request.get('/api/testpilot/directory?projectId=local&kind=runs&mode=ids')
  const { ids } = await result.json()
  assert.equal(ids.length, 88)
  assert(!ids.includes('r01') && !ids.includes('r29') && ids.includes('r52'))
  console.log(
    'PASS: browser lazy groups, retained pages, deep plan and run, filtered cleanup, generation, batch and preparation.',
  )
}
const assert = require('node:assert/strict')
const { spawn, execFileSync } = require('node:child_process')
const path = require('node:path')
const net = require('node:net')
const { once } = require('node:events')
const { setTimeout: delay } = require('node:timers/promises')
const { chromium } = require(process.env.PLAYWRIGHT_PATH || 'playwright')

async function run() {
  const root = path.resolve(__dirname, '..')
  const contract =
    process.env.TESTPILOT_CONTRACT_DLL || path.join(root, 'tests/AiContract/bin/Debug/net10.0/AiContract.dll')
  const data = execFileSync('dotnet', [contract, '--directory-fixture'], { encoding: 'utf8' })
    .trim()
    .split(/\r?\n/)
    .at(-1)
  const realpath = require('node:fs').realpathSync.native
  assert.equal(realpath(path.dirname(data)), realpath(require('node:os').tmpdir()))
  assert.match(path.basename(data), /^testpilot-browser-[a-f0-9]{32}$/)
  const listener = net.createServer().listen(0, '127.0.0.1')
  await once(listener, 'listening')
  const port = String(listener.address().port)
  listener.close()
  await once(listener, 'close')
  const url = 'http://127.0.0.1:' + port
  const password = require('node:crypto').randomUUID()
  const host = spawn(
    'dotnet',
    [
      process.env.TESTPILOT_HOST_DLL || path.join(path.dirname(contract), 'TestPilot.Api.dll'),
      '--contentRoot',
      path.join(root, 'TestPilot.Api'),
      '--Port',
      port,
      ...(process.env.TESTPILOT_TEST_WEBROOT ? ['--webroot', process.env.TESTPILOT_TEST_WEBROOT] : []),
      '--ListenAddress',
      '127.0.0.1',
    ],
    {
      windowsHide: true,
      stdio: 'inherit',
      env: {
        ...process.env,
        TESTPILOT_DATA_DIR: data,
        TESTPILOT_ACCESS_PASSWORD: password,
        Database__Provider: 'Sqlite',
        Database__ConnectionString: 'Pooling=False',
        Database__AutoCreateTables: 'true',
      },
    },
  )
  let browser
  try {
    for (let i = 0; i < 80; i++) {
      if (host.exitCode !== null) throw Error('测试宿主启动失败')
      try {
        if ((await fetch(url + '/access/session')).ok) break
      } catch {}
      await delay(150)
    }
    browser = await chromium.launch({
      executablePath:
        process.env.TESTPILOT_BROWSER || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
      headless: true,
    })
    const page = await browser.newPage({ baseURL: url, viewport: { width: 1440, height: 860 } })
    page.setDefaultTimeout(8000)
    const errors = [],
      requests = []
    page.on('pageerror', (e) => errors.push(e.message))
    page.on('response', (r) => {
      if (r.status() >= 400) errors.push(r.url() + ' ' + r.status())
    })
    page.on('request', (r) => {
      if (r.url().includes('/api/testpilot/')) requests.push(r.url().split('/api/testpilot/')[1])
    })
    const login = await page.request.post('/access/login', {
      data: { username: 'admin', password },
      headers: { origin: url },
    })
    assert(login.ok(), await login.text())
    await page.goto('/')
    await check(page, requests)
    assert.deepEqual(errors, [])
  } finally {
    await browser?.close()
    if (host.exitCode === null && host.signalCode === null) {
      const stopped = once(host, 'exit')
      host.kill()
      await stopped
    }
    require('node:fs').rmSync(data, { recursive: true, force: true, maxRetries: 3 })
  }
}
run().catch((e) => {
  console.error(e)
  process.exitCode = 1
})
