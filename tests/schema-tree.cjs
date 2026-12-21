// Exercise the rendered field positions and old catalog descriptions in an isolated workspace.
const assert = require('node:assert/strict')
const { spawn } = require('node:child_process')
const fs = require('node:fs')
const net = require('node:net')
const path = require('node:path')
const { chromium } = require(process.env.PLAYWRIGHT_PATH || 'playwright')
const root = path.resolve(__dirname, '..')
const data = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'testpilot-tree-'))
const spec = path.join(data, 'tree.json')
const legacy = (expression) => '[代码推断] 取值自代码表达式 ' + expression + '。未从代码确认的业务含义不作推测。'
const product = {
  type: 'object',
  properties: {
    product_name: { type: 'string', description: legacy('product.name') },
    product_code: { type: 'string', description: legacy('product.code') },
    header: { type: 'array', description: '属性类别和对应的数据', items: { type: 'string' } },
    data: { type: 'array', description: legacy('dataGroups；变量初始化为 rows\n.Select(g => g.Key)'),
      items: { type: 'object', properties: {
        data_code: { type: 'string', description: legacy('g.Key') },
        params_data: { type: 'object', description: '{"{params_code}": [{params_data.data_json}]}',
          additionalProperties: { type: 'array', items: { type: 'string' } } },
      } } },
  },
}
const schema = { type: 'object', properties: {
  status: { type: 'object', properties: {
    code: { type: 'integer', format: 'int32', description: '编码' },
    msg: { type: 'string', description: '消息' },
  } },
  data: { $ref: '#/components/schemas/Product', description: '[代码推断] 根据返回值及 data 赋值展开；可能因业务分支返回空值。' },
} }
fs.writeFileSync(spec, JSON.stringify({ openapi: '3.0.1', components: { schemas: { Product: product } },
  paths: { '/public/catalog': { post: { requestBody: { content: { 'application/json': { schema: { $ref: '#/components/schemas/Product' } } } },
    responses: { 200: { description: 'OK', content: { 'application/json': { schema } } } } } } } }))

async function run() {
  const socket = net.createServer()
  await new Promise(resolve => socket.listen(0, '127.0.0.1', resolve))
  const port = socket.address().port
  await new Promise(resolve => socket.close(resolve))
  const dll = process.env.TESTPILOT_HOST_DLL || path.join(root, 'TestPilot.Api/bin/Web/Debug/net10.0/TestPilot.Api.dll')
  const host = spawn('dotnet', [dll, '--contentRoot', path.join(root, 'TestPilot.Api'), '--Port', String(port), '--OpenApiPath', spec],
    { cwd: root, windowsHide: true, env: { ...process.env, TESTPILOT_DATA_DIR: data,
      TESTPILOT_ACCESS_PASSWORD: 'tree-test-only', ListenAddress: '127.0.0.1',
      Database__Provider: 'Sqlite', Database__ConnectionString: 'Pooling=False', Database__AutoCreateTables: 'true' } })
  let browser, log = ''
  host.stdout.on('data', chunk => log += chunk)
  host.stderr.on('data', chunk => log += chunk)
  try {
    const base = 'http://127.0.0.1:' + port
    for (let i = 0; i < 150; i++) {
      if (host.exitCode !== null) throw Error(log)
      try { await fetch(base); break } catch { await new Promise(resolve => setTimeout(resolve, 100)) }
    }
    browser = await chromium.launch({ channel: 'msedge', headless: true })
    const page = await browser.newPage({ viewport: { width: 1440, height: 980 } })
    page.setDefaultTimeout(8000)
    await page.goto(base)
    await page.locator('#access-username').fill('admin')
    await page.locator('#access-password').fill('tree-test-only')
    await page.locator('#access-login button[type="submit"]').click()
    await page.locator('nav [data-view="apis"]').click()
    const tree = page.getByRole('table', { name: '响应字段' })
    const expand = name => tree.getByRole('button', { name: '展开' + name, exact: true }).click()
    await expand('data')
    await expand('data')
    await expand('[]')
    await expand('params_data')
    await expand('<任意属性>')
    const labels = await tree.locator('.field-description').allTextContents()
    assert.deepEqual(labels.map(t => t.trim()), ['', '返回数据，可能为空。', '产品名称', '产品编码', '属性类别和对应的数据', '数据列表', '', '数据编码', '以参数编码为键，每个键对应一个数据列表。', '', ''])
    const request = page.getByRole('table', { name: '请求字段' })
    assert.match(await request.innerText(), /产品名称/)
    assert.doesNotMatch(await request.innerText(), /代码推断|Select|product\.name/)
    await expand('status')
    for (const width of [1440, 760, 320]) {
      await page.setViewportSize({ width, height: 980 })
      const title = page.locator('#main .detail-header h1')
      assert.ok(await title.evaluate(el => el.clientHeight <= Math.ceil(parseFloat(getComputedStyle(el).lineHeight))),
        'API title should fit on one line at ' + width)
      const code = tree.getByRole('row').filter({ hasText: 'int32' })
      const typeBox = await code.locator('.tree-type').boundingBox()
      const formatBox = await code.locator('small').boundingBox()
      assert.ok(formatBox.x > typeBox.x && Math.abs(formatBox.y - typeBox.y) < 6, 'integer and int32 must share a line at ' + width)
      const x = await tree.locator('.field-name code').evaluateAll(nodes => nodes.filter(n => !['code', 'msg'].includes(n.textContent)).map(n => n.getBoundingClientRect().left))
      assert.equal(x[0], x[1])
      assert.equal(x[2], x[4])
      assert.equal(x[2], x[5])
      assert.equal(x[7], x[8])
      for (const i of [2, 6, 7, 9, 10]) assert.ok(x[i] > x[i - 1], JSON.stringify(x))
      if (width === 1440) await tree.screenshot({ path: path.join(root, 'test-output/schema-tree.png') })
    }
    const deepFieldFits = await tree.locator('.field-name').last().evaluate(field => {
      const row = field.parentElement.cloneNode(true)
      row.querySelector('.field-name').style.setProperty('--level', 12)
      const code = row.querySelector('.field-name code')
      code.textContent = 'data_code'
      field.parentElement.after(row)
      try { return code.clientHeight <= Math.ceil(parseFloat(getComputedStyle(code).lineHeight)) }
      finally { row.remove() }
    })
    assert.ok(deepFieldFits, 'a short field name must still fit at the maximum nesting depth')
    await tree.getByRole('button', { name: '折叠status', exact: true }).click()
    await tree.getByRole('button', { name: '折叠data', exact: true }).last().click()
    assert.equal(await tree.locator('.field-name').count(), 6)
    await tree.getByRole('button', { name: '折叠data', exact: true }).click()
    assert.equal(await tree.locator('.field-name').count(), 2)
    console.log('PASS: request/response prose, nested arrays, dictionary, sibling alignment and folding at desktop and narrow widths.')
  } finally {
    await browser?.close()
    host.kill()
  }
}
run().catch(e => { console.error(e); process.exitCode = 1 })
