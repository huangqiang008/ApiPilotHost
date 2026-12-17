<script setup lang="ts">
import { ElButton, ElInput, ElSelect } from 'element-plus'
import { ref } from 'vue'
import { useWorkbench } from '../stores/workbench'
import { part, request, toast, message } from '../api/http'
import { clone, json, statusText } from '../utils/display'
import type { Environment } from '../types'
import EnvironmentOptions from '../components/EnvironmentOptions.vue'
const wb = useWorkbench()
const project = ref(clone(wb.project!)),
  busy = ref(false)
function edit(e: Environment) {
  const headers = { ...e.headers }
  const key = Object.keys(headers).find((k) => k.toLowerCase() === 'token')
  const token = key ? headers[key] : ''
  if (key) delete headers[key]
  return {
    id: e.id,
    projectId: wb.workspace.projectId,
    revision: wb.workspace.environmentRevision,
    name: e.name,
    baseUrl: e.baseUrl,
    token,
    headers: json(headers),
    variables: json(e.variables || {}),
    roles: clone(e.roleCredentials || []),
  }
}
function create() {
  const id =
    'env_' +
    Array.from(crypto.getRandomValues(new Uint8Array(16)), (n) => n.toString(16).padStart(2, '0')).join('')
  return edit({
    id,
    name: '测试环境',
    baseUrl: 'http://localhost:8001',
    headers: {},
    variables: {},
    roleCredentials: [],
  })
}
const form = ref(wb.workspace.environments.length ? edit(wb.workspace.environments[0]) : create())
function pick(id: string) {
  const env = wb.workspace.environments.find((e) => e.id === id)
  if (env) form.value = edit(env)
}
async function saveEnvironment() {
  const e = form.value
  const headers = JSON.parse(e.headers),
    variables = JSON.parse(e.variables)
  if ([headers, variables].some((x) => !x || typeof x !== 'object' || Array.isArray(x)))
    throw Error('请求头和变量须为JSON对象')
  if (Object.keys(headers).some((k) => k.toLowerCase() === 'token')) throw Error('请在公共token栏填写token')
  if (e.token) headers.token = e.token
  // 前缀可能带有有意义的尾部空格，仅去除角色和请求头名称周围的空白。
  const roleCredentials = e.roles.map((r) => ({ ...r, role: r.role.trim(), headerName: r.headerName.trim() }))
  busy.value = true
  message.value = ''
  try {
    await request('environments/' + part(e.id) + '?projectId=' + part(e.projectId) + '&revision=' + part(e.revision), 'PUT', {
      name: e.name,
      baseUrl: e.baseUrl,
      headers,
      variables,
      roleCredentials,
    })
    await wb.load()
    pick(e.id)
    toast('环境已保存')
  } finally {
    busy.value = false
  }
}
async function saveProject() {
  busy.value = true
  try {
    const p = project.value
    await request('projects/' + part(p.id), 'PUT', {
      name: p.name.trim(),
      sourcePath: p.sourcePath?.trim() || null,
    })
    await wb.load()
    toast('项目已保存')
  } finally {
    busy.value = false
  }
}
async function createProject() {
  const name = prompt('项目名称')?.trim()
  if (name) {
    await request('projects', 'POST', { name })
    await wb.refresh()
  }
}
</script>
<template>
  <h1>设置</h1>
  <section class="card">
    <h2>项目</h2>
    <label>
      名称
      <el-input id="project-name" v-model="project.name" />
    </label>
    <label>
      源码目录或Web项目文件
      <el-input id="project-source" v-model="project.sourcePath" placeholder="供智能体扫描和读取源码" />
    </label>
    <label v-if="wb.project?.dataDirectory">
      测试数据目录
      <el-input id="project-data" :model-value="wb.project.dataDirectory" readonly />
    </label>
    <div class="actions">
      <el-button id="new-project" :disabled="busy" @click="createProject">新建项目</el-button>
      <el-button id="save-project" :disabled="busy" @click="saveProject">保存项目设置</el-button>
    </div>
  </section>
  <section class="card">
    <h2>执行环境</h2>
    <label>
      选择环境
      <el-select id="environment-picker" :model-value="form.id" @change="pick">
        <EnvironmentOptions :items="wb.workspace.environments" />
      </el-select>
    </label>
    <div id="environment-fields" :key="form.id">
      <label>
        名称
        <el-input id="env-name" v-model="form.name" />
      </label>
      <label>
        服务地址
        <el-input id="env-url" v-model="form.baseUrl" type="url" />
      </label>
      <h3>角色token</h3>
      <p class="muted">
        在此按角色录入一次，本环境所有计划共用。智能体根据场景为步骤选择角色，执行时自动使用对应token。不同环境分别配置，角色名称保持一致。
      </p>
      <div id="role-credentials">
        <fieldset v-for="(role, i) in form.roles" :key="i" class="role-credential">
          <div class="role-credential-main">
            <label>
              角色名称
              <el-input data-role="role" v-model="role.role" placeholder="如：管理员、普通用户A" />
            </label>
            <label>
              Token
              <el-input
                data-role="token"
                type="password"
                v-model="role.token"
                autocomplete="off"
                placeholder="可留空，执行前补充"
              />
            </label>
            <el-button data-remove-role @click="form.roles.splice(i, 1)">移除</el-button>
          </div>
          <details>
            <summary>认证请求头（默认 token）</summary>
            <div class="role-credential-main">
              <label>
                请求头名称
                <el-input data-role="headerName" v-model="role.headerName" />
              </label>
              <label>
                前缀
                <el-input
                  data-role="prefix"
                  v-model="role.prefix"
                  placeholder="Authorization 使用 Bearer 加一个空格"
                />
              </label>
            </div>
          </details>
        </fieldset>
      </div>
      <el-button
        id="add-role-credential"
        @click="form.roles.push({ role: '', token: '', prefix: '', headerName: 'token' })"
      >
        添加角色
      </el-button>
      <h3>默认认证与公共配置</h3>
      <label>
        公共token
        <el-input id="env-token" type="password" v-model="form.token" autocomplete="off" />
        <small class="muted">未指定角色的步骤沿用此配置。</small>
      </label>
      <label>
        其他公共请求头
        <el-input type="textarea" id="env-headers" v-model="form.headers" class="code" :rows="3" />
      </label>
      <label>
        环境变量
        <el-input type="textarea" id="env-vars" v-model="form.variables" class="code" :rows="3" />
      </label>
    </div>
    <div class="actions">
      <el-button id="new-environment" @click="form = create()">新建环境</el-button>
      <el-button id="save-environment" type="primary" :disabled="busy" @click="saveEnvironment">
        保存环境
      </el-button>
    </div>
  </section>
  <h3>最近执行任务</h3>
  <p v-for="e in wb.workspace.executions.slice(0, 6)" :key="e.id">
    {{ e.name }} · {{ statusText(e.status) }}
    <el-button :data-monitor="e.id" @click="wb.monitorId = e.id">查看进度或结果</el-button>
  </p>
  <p v-if="!wb.workspace.executions.length" class="muted">暂无任务。</p>
</template>
