const assert = require('node:assert/strict')

function selectRoot(control) {
  return control.locator(
    'xpath=ancestor-or-self::*[contains(concat(" ", normalize-space(@class), " "), " el-select ")][1]',
  )
}

async function choose(control, label) {
  const root = selectRoot(control)
  await root.locator('.el-select__wrapper').click()
  const listId = await root.getByRole('combobox').getAttribute('aria-controls')
  const list = control.page().locator(`[id="${listId}"]`)
  await list.getByRole('option', { name: label, exact: typeof label === 'string' }).click()
  await list.waitFor({ state: 'hidden' })
}

async function selectedText(control) {
  return selectRoot(control).locator('.el-select__selected-item:not(.el-select__input-wrapper)').innerText()
}

async function confirmClick(page, selector, accept, ...expected) {
  await page.locator(selector).click()
  const box = page.locator('.el-message-box')
  const text = await box.innerText()
  for (const part of expected) assert.ok(text.includes(part), text)
  await box
    .getByRole('button', {
      name: accept ? /^(确认执行|确认删除|重新读取|查看详情)$/ : '取消',
    })
    .click()
  await box.waitFor({ state: 'hidden' })
}

module.exports = { choose, selectedText, confirmClick }

// 单独运行时检查业务模板，忽略 Element Plus 内部生成的 HTML。
if (require.main === module) {
  const fs = require('node:fs')
  const path = require('node:path')
  const web = path.resolve(__dirname, '../TestPilot.Web')
  const { parse } = require('node:module').createRequire(path.join(web, 'package.json'))('vue/compiler-sfc')
  const src = path.join(web, 'src')
  const native =
    /^(input|label|textarea|select|option|optgroup|button|form|fieldset|datalist|details|summary|dialog|table|tr|td|th|progress|meter|a)$/
  const issues = []
  const counts = new Map()
  let templates = 0
  for (const file of fs.readdirSync(src, { recursive: true })) {
    if (!/\.(vue|ts)$/.test(file)) continue
    const source = fs.readFileSync(path.join(src, file), 'utf8')
    if (/(?:\bwindow\.|(?<!\.))\b(?:confirm|prompt|alert)\s*\(/.test(source))
      issues.push(file + ' 使用浏览器弹窗')
    if (!file.endsWith('.vue')) continue
    const { descriptor, errors } = parse(source, { filename: file })
    assert.deepEqual(errors, [])
    if (!descriptor.template) continue
    templates++
    const imports = [descriptor.scriptSetup?.content, descriptor.script?.content].join('\n')
    function visit(node) {
      const tag = node.tag
      if (native.test(tag)) issues.push(file + ' 第 ' + node.loc.start.line + ' 行使用原生 ' + tag)
      if (tag?.startsWith('el-')) {
        const name = tag
          .split('-')
          .map((s) => s[0].toUpperCase() + s.slice(1))
          .join('')
        if (!new RegExp('\\b' + name + '\\b').test(imports)) issues.push(file + ' 缺少 ' + name)
        counts.set(name, (counts.get(name) || 0) + 1)
      }
      for (const child of node.children || []) visit(child)
    }
    visit(descriptor.template.ast)
  }
  assert.ok(templates > 0)
  assert.deepEqual(issues, [])
  console.log(
    'PASS:',
    templates,
    'Vue templates,',
    counts.size,
    'Element Plus component types,',
    counts.get('ElSelect'),
    'ElSelect controls.',
  )
}
