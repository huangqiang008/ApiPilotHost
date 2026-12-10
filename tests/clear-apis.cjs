// Isolated host and data directory; never calls business APIs.
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { mkdtempSync } = require('node:fs');
const { tmpdir } = require('node:os');
const path = require('node:path');
const root = path.resolve(__dirname, '..');
const dll = process.env.APIPILOT_TEST_DLL || path.join(root, 'bin/Debug/net10.0/ApiVerifyHost.dll');
const data = mkdtempSync(path.join(tmpdir(), 'apiverify-clear-'));
const base = 'http://127.0.0.1:17885/api/apiverify/';
let host;
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
async function api(route, method = 'GET', body, status = 200) {
  const response = await fetch(base + route, { method, headers: body ? { 'Content-Type': 'application/json' } : {}, body: body ? JSON.stringify(body) : undefined });
  const text = await response.text();
  assert.equal(response.status, status, text);
  return text ? JSON.parse(text) : null;
}
async function start() {
  host = spawn('dotnet', [dll, '--Port', '17885', '--OpenApiPath', path.resolve(root, '../docs/api/openapi.json')], { cwd: root, env: { ...process.env, APIPILOT_DATA_DIR: data }, stdio: ['ignore', 'pipe', 'pipe'] });
  let log = '';
  host.stdout.on('data', chunk => log += chunk);
  host.stderr.on('data', chunk => log += chunk);
  for (let i = 0; i < 100; i++) {
    try { await api('projects'); return; } catch {}
    if (host.exitCode !== null) throw Error(log);
    await delay(100);
  }
  throw Error(log || 'Host did not start');
}
async function stop() {
  if (!host || host.exitCode !== null) return;
  const exit = new Promise(resolve => host.once('exit', resolve));
  host.kill();
  await exit;
}
const fixture = { openapi: '3.0.1', components: { schemas: { Fixture: { type: 'object', properties: { id: { type: 'integer' } } } } }, paths: { '/fixture': { get: { responses: { 200: { description: 'ok', content: { 'application/json': { schema: { $ref: '#/components/schemas/Fixture' } } } } } } } } };
async function main() {
  await start();
  const original = (await api('projects')).find(p => p.active);
  assert.ok((await api('workspace')).apis.length > 0, 'first launch seeds default catalog');
  await api('apis/import', 'POST', fixture);
  await api('plans/fixture', 'PUT', { id: 'fixture', name: 'Snapshot', environmentId: 'local', steps: [{ id: 'step', apiId: 'GET:/fixture', name: 'Read', input: {}, extract: [], assertions: [] }] });
  const before = await api('workspace');
  const other = await api('projects', 'POST', { name: 'Other' });
  await api('apis/import', 'POST', fixture);
  // Explicit project id protects a clear action even if the active project changes.
  const cleared = await api(`projects/${original.id}/apis`, 'DELETE');
  assert.equal(cleared.removed, before.apis.length);
  assert.equal((await api('workspace')).apis.length, 1);
  await api(`projects/${original.id}/activate`, 'PUT', undefined, 204);
  const empty = await api('workspace');
  assert.equal(empty.apis.length, 0);
  assert.deepEqual(empty.schemas, {});
  assert.deepEqual(empty.environments, before.environments);
  assert.deepEqual(empty.plans, before.plans);
  assert.deepEqual(empty.runs, before.runs);
  assert.deepEqual((await api('plans/fixture/validate', 'POST')).errors, []);
  assert.equal((await api(`projects/${original.id}/apis`, 'DELETE')).removed, 0);
  await api('projects/missing/apis', 'DELETE', undefined, 404);
  await stop(); await start();
  assert.equal((await api('workspace')).apis.length, 0, 'cleared default stays empty after restart');
  await api('apis/import', 'POST', fixture);
  assert.equal((await api('workspace')).apis.length, 1, 'import works after clear');
  const blank = await api('projects', 'POST', { name: 'Blank' });
  await stop(); await start();
  assert.equal((await api('workspace')).projectId, blank.id);
  assert.equal((await api('workspace')).apis.length, 0, 'new empty project stays empty after restart');
  await api(`projects/${other.id}/activate`, 'PUT', undefined, 204);
  assert.equal((await api('workspace')).apis.length, 1, 'other project persists');
  console.log('PASS: clear, schemas, snapshots, project isolation, restart persistence, reimport, empty project startup');
}
main().catch(error => { console.error(error); process.exitCode = 1; }).finally(stop);
