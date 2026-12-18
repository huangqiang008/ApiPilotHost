// 在 api-directory 的临时工作区复用同一个登录会话，分别操作两个标签页。
const assert = require('node:assert/strict')
const { choose, selectedText } = require('./element-controls.cjs')

module.exports = async function projectIsolation(page, base, projectId, original) {
  const peer = await page.context().newPage()
  const independent = await page.context().browser().newContext()
  const remote = await independent.newPage()
  remote.setDefaultTimeout(8000)
  const root = base + '/api/testpilot/'
  const http = page.request
  async function rpc(name, args = {}, error = false) {
    const response = await http.post(root + 'mcp', {
      data: { jsonrpc: '2.0', id: 1, method: 'tools/call', params: { name, arguments: args } },
    })
    assert.equal(response.status(), 200)
    const { result } = await response.json()
    assert.equal(result.isError, error, error ? name : result.content[0].text.slice(0, 180))
    return result.structuredContent
  }
  async function check(tab, expected) {
    await tab.locator('#project-picker').waitFor()
    assert.equal(await selectedText(tab.locator('#project-picker')), expected)
  }
  try {
    await Promise.all([peer.goto(base), page.reload()])
    await Promise.all([check(peer, original), check(page, '空项目')])
    await peer.locator('nav [data-view="apis"]').click()
    await peer.locator('#main .route').getByText('/api/v1/Orders/00', { exact: true }).waitFor()
    const login = await remote.request.post(base + '/access/login', {
      data: { username: 'admin', password: 'test-workbench-only' },
    })
    assert.equal(login.status(), 200)
    const other = await remote.request.post(root + 'projects', { data: { name: '项目C' } })
    const second = (await other.json()).id
    const metadata = (await (await http.get(root + 'projects')).json()).find(p => p.id === second)
    const rename = name => http.put(root + 'projects/' + second, { data: { name, revision: metadata.revision } })
    assert.equal((await rename('更新后的项目')).status(), 204)
    assert.equal((await rename('过期编辑')).status(), 409)
    const enabled = await http.put(root + 'mcp/config', { data: { enabled: true, baseUrl: base } })
    assert.ok(enabled.ok())
    const list = await rpc('testpilot_list_projects')
    assert.ok(list.projects.some(p => p.projectId === second && p.name === '更新后的项目'))
    await rpc('testpilot_get_plan_context', {}, true)
    await rpc('testpilot_get_apis', { project_id: 'unknown' }, true)
    assert.equal((await http.get(root + 'preparations')).status(), 400)
    assert.equal((await http.get(root + 'directory?kind=plans&projectId=unknown')).status(), 404)
    assert.equal((await http.get(root + 'workspace?projectId=unknown')).status(), 404)
    const context = id => rpc('testpilot_get_plan_context', { project_id: id })
    const [a, b] = await Promise.all([context(projectId), context(second)])
    assert.notEqual(a.revision, b.revision)
    const save = (id, revision, goal, error = false) => rpc('testpilot_save_plans', {
      project_id: id, revision, plans: [],
      generation: { mode: 'selfTest', goal, summary: '范围仅含单元测试，无集成接口', gaps: [],
        sources: [{ id: 's', kind: 'requirement', location: 'fixture', version: '1', excerpt: '单元测试' }] },
    }, error)
    await save(second, a.revision, '错误项目', true)
    await Promise.all([save(projectId, a.revision, 'A'), save(second, b.revision, 'B')])
    await save(projectId, a.revision, '过期', true)
    assert.deepEqual((await context(projectId)).generations.map(g => g.goal), ['A'])
    assert.deepEqual((await context(second)).generations.map(g => g.goal), ['B'])
    assert.equal((await rpc('testpilot_get_apis', { project_id: projectId })).total, 0)
    assert.equal((await rpc('testpilot_get_apis', { project_id: 'local' })).total, 56)
    await Promise.all([peer.reload(), page.reload()])
    await Promise.all([check(peer, original), check(page, '空项目')])
    assert.equal((await (await http.get(root + 'workspace')).json()).projectId, 'local')
    await remote.goto(base)
    await choose(remote.locator('#project-picker'), '更新后的项目')
    await remote.locator('#refresh:not([disabled])').waitFor()
    await check(remote, '更新后的项目')
    await check(page, '空项目')
    await check(peer, original)
    const workspace = async (client, id) => (await client.get(root + 'workspace?projectId=' + id)).json()
    const [left, right] = await Promise.all([workspace(http, second), workspace(remote.request, second)])
    assert.equal(left.environmentRevision, right.environmentRevision)
    const update = (client, ws, name) => client.put(
      root + 'environments/local?projectId=' + ws.projectId + '&revision=' + ws.environmentRevision,
      { data: { ...ws.environments[0], name } },
    )
    const writes = await Promise.all([update(http, left, '甲'), update(remote.request, right, '乙')])
    assert.deepEqual(writes.map(w => w.status()).sort(), [200, 409])
    const saved = (await workspace(http, second)).environments[0].name
    assert.equal(saved, writes[0].ok() ? '甲' : '乙')
    assert.notEqual((await workspace(http, projectId)).environments[0].name, saved)
    assert.equal((await http.delete(root + 'projects/' + second)).status(), 204)
    assert.equal((await update(remote.request, right, '失效写入')).status(), 404)
    await remote.locator('#refresh').click()
    await remote.locator('#refresh:not([disabled])').waitFor()
    await check(remote, original)
    await check(page, '空项目')
    console.log('PASS: two logins, independent tabs, MCP project isolation, concurrent edits and deleted project handling.')
  } finally {
    await independent.close()
    await peer.close()
  }
}
