const assert = require('node:assert/strict')

module.exports = async function workspaceTabs({ page, out, path }) {
  const tab = (view) => page.locator(`[data-tab="${view}"]`)
  const menu = (view) => page.locator(`nav [data-view="${view}"]`)
  const close = (view) => tab(view).locator('..').locator('.is-icon-close')
  const search = page.locator('#search')
  const main = page.locator('#main')
  assert.equal(await page.locator('[data-tab]').count(), 6)
  assert.equal(await close('overview').count(), 0)
  await tab('plans').click()
  await search.fill('核心业务')
  await page.locator('#prepare-generation').click()
  await page.locator('#generation-goal').fill('检查订单取消流程')
  await menu('apis').click()
  assert.equal(await search.inputValue(), '')
  await search.fill('Catalog')
  await page.locator('#directory-actions').click()
  await page.locator('#cleanup-apis').click()
  await page.locator('[data-cleanup-id]').first().click()
  await tab('settings').click()
  await page.locator('#new-project').click()
  const prompt = page.locator('.el-message-box')
  await prompt.getByRole('button', { name: '创建', exact: true }).click()
  await prompt.getByText('请输入项目名称', { exact: true }).waitFor()
  await prompt.getByRole('button', { name: '取消' }).click()
  await prompt.waitFor({ state: 'hidden' })
  await page.locator('#project-name').fill('未保存的项目名称')
  const scroll = await main.evaluate(
    (el) => (el.scrollTop = Math.min(230, el.scrollHeight - el.clientHeight)),
  )
  assert.ok(scroll > 0)
  await menu('plans').click()
  await menu('plans').click()
  assert.equal(await page.locator('[data-tab]').count(), 6)
  assert.equal(await search.inputValue(), '核心业务')
  assert.equal(await page.locator('#generation-goal').inputValue(), '检查订单取消流程')
  await tab('apis').click()
  assert.equal(await search.inputValue(), 'Catalog')
  assert.equal(await page.locator('[data-cleanup-id]').first().locator('input').isChecked(), true)
  await tab('settings').click()
  assert.equal(await main.evaluate((el) => el.scrollTop), scroll)
  assert.equal(await page.locator('#project-name').inputValue(), '未保存的项目名称')
  await tab('overview').click()
  await page.screenshot({ path: path.join(out, 'workspace-tabs.png') })
  await page.locator('#result-status').press('Enter')
  await page.getByRole('option', { name: '全部', exact: true }).waitFor()
  await page.screenshot({
    path: path.join(out, 'element-selects.png'),
    animations: 'disabled',
  })
  await page.keyboard.press('Escape')
  await close('settings').click()
  assert.equal(await tab('overview').locator('..').getAttribute('aria-selected'), 'true')
  await menu('settings').click()
  assert.notEqual(await page.locator('#project-name').inputValue(), '未保存的项目名称')
  await close('settings').click()
  assert.equal(await tab('runs').locator('..').getAttribute('aria-selected'), 'true')
  await page.setViewportSize({ width: 390, height: 844 })
  await menu('settings').click()
  await page.waitForFunction(
    () => document.querySelector('[data-tab="settings"]').getBoundingClientRect().right <= innerWidth,
  )
  await page.screenshot({
    path: path.join(out, 'workspace-mobile.png'),
    animations: 'disabled',
  })
  await page.locator('.workspace-tabs .el-tabs__nav-wrap.is-scrollable').waitFor()
  await menu('overview').click()
  await page.waitForFunction(
    () => document.querySelector('[data-tab="overview"]').getBoundingClientRect().left >= 54,
  )
  await page.setViewportSize({ width: 1440, height: 1000 })
  await page.locator('#refresh').click()
  await page.locator('#refresh:not([disabled])').waitFor()
  await tab('plans').click()
  assert.equal(await search.inputValue(), '')
  assert.equal(await page.locator('#generation-goal').count(), 0)
  console.log(
    'PASS: six tabs, independent searches and drafts, scroll restoration, close, mobile overflow and refresh.',
  )
}
