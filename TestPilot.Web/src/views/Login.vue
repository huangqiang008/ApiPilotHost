<script setup lang="ts">
import { getSession, signIn } from '../api/access'
import { ElButton, ElInput, ElForm, ElFormItem, ElAlert, type FormInstance } from 'element-plus'
import { User, Lock } from '@element-plus/icons-vue'
import { ref, onMounted, reactive, computed } from 'vue'
import logo from '../assets/testpilot.svg'

const account = reactive({ username: '', password: '', repeat: '' })
const form = ref<FormInstance>()
function checkRepeat(_rule: unknown, value: string, done: (error?: Error) => void) {
  done(value === account.password ? undefined : new Error('两次输入的密码不一致。'))
}
const error = ref(''),
  busy = ref(false)
const mode = ref<'loading' | 'setup' | 'login' | 'remote' | 'offline'>('loading')
const localAccessUrl = computed(() => {
  try {
    const url = new URL(location.href)
    url.hostname = '127.0.0.1'
    url.pathname = '/login.html'
    url.search = ''
    url.hash = ''
    return url.toString()
  } catch {
    return '/login.html'
  }
})
function openLocalSetup() {
  location.replace(localAccessUrl.value)
}
async function checkSession() {
  mode.value = 'loading'
  error.value = ''
  try {
    const session = await getSession()
    if (session.authenticated) return location.replace('/')
    mode.value = session.canSetup ? 'setup' : session.setupRequired ? 'remote' : 'login'
  } catch {
    mode.value = 'offline'
  }
}
onMounted(checkSession)
async function login() {
  if (busy.value) return
  error.value = ''
  const setup = mode.value === 'setup'
  if (!form.value || !(await form.value.validate(() => {})) || busy.value) return
  busy.value = true
  try {
    await signIn(account.username.trim(), account.password, setup)
    account.password = account.repeat = ''
    location.replace('/')
  } catch (e) {
    error.value = e instanceof Error ? e.message : '无法连接工作台，请稍后重试。'
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <main class="access-login">
    <section class="login-art">
      <div class="wordmark">
        <img :src="logo" alt="" />
        TestPilot
      </div>
      <div class="intro">
        <h1>API 自动化测试平台</h1>
        <p>管理接口，编排测试计划，追踪每一次执行结果。</p>
      </div>
      <svg class="flight" viewBox="0 0 660 400" fill="none" aria-hidden="true">
        <defs>
          <linearGradient id="curve" x1="0" y1="1" x2="1" y2="0">
            <stop stop-color="#4364ff" stop-opacity="0" />
            <stop offset=".55" stop-color="#648eff" />
            <stop offset="1" stop-color="#a4fdff" />
          </linearGradient>
          <linearGradient id="wing" x1="0" y1="0" x2=".6" y2=".9">
            <stop stop-color="#fff" />
            <stop offset="1" stop-color="#82c4ff" />
          </linearGradient>
          <g id="verified">
            <circle r="29" stroke="#5be2ca" stroke-opacity=".23" />
            <circle r="18" fill="#193866" stroke="#5be2ca" stroke-width="2" />
            <path
              d="m-8 0 5 5 11-11"
              stroke="#64f7d0"
              stroke-width="3"
              stroke-linecap="round"
              stroke-linejoin="round"
            />
          </g>
        </defs>
        <g transform="rotate(-19 340 220)" stroke="#749dff" stroke-opacity=".22">
          <ellipse cx="340" cy="220" rx="346" ry="103" />
          <ellipse cx="340" cy="220" rx="298" ry="78" stroke-dasharray="3 7" />
        </g>
        <path
          d="M-60 350C98 370 135 224 253 218S400 281 514 94"
          stroke="url(#curve)"
          stroke-width="12"
          opacity=".13"
        />
        <path d="M-60 350C98 370 135 224 253 218S400 281 514 94" stroke="url(#curve)" stroke-width="3" />
        <use href="#verified" x="130" y="278" />
        <use href="#verified" x="268" y="218" />
        <use href="#verified" x="408" y="207" />
        <g transform="translate(503 108) rotate(-12)">
          <path d="M-92-21 92-71-16 34Z" fill="url(#wing)" />
          <path d="M-16 34 92-71-24 71Z" fill="#558efa" />
          <path d="M-24 71 4 18 24 33Z" fill="#3262ca" />
          <path d="M4 18 92-71 45 78Z" fill="url(#wing)" />
        </g>
        <g fill="#88bfff">
          <circle cx="84" cy="199" r="4" />
          <circle cx="580" cy="234" r="4" />
          <circle cx="329" cy="102" r="3" />
          <circle cx="523" cy="310" r="2" />
        </g>
      </svg>
    </section>
    <section class="login-pane">
      <div class="login-box">
        <div class="wordmark">
          <img :src="logo" alt="" />
          TestPilot
        </div>
        <template v-if="mode === 'login' || mode === 'setup'">
          <h2>{{ mode === 'setup' ? '创建工作台账号' : '登录工作台' }}</h2>
          <p>
            {{
              mode === 'setup'
                ? '首次使用，请设置工作台的登录账号和密码。'
                : '请输入账号和密码，登录 TestPilot。'
            }}
          </p>
          <el-form
            ref="form"
            :model="account"
            :validate-on-rule-change="false"
            id="access-login"
            label-position="top"
            @submit.prevent="login"
          >
            <el-form-item
              label="账号"
              prop="username"
              :rules="{ required: true, whitespace: true, message: '请输入账号。', trigger: 'blur' }"
            >
              <el-input
                id="access-username"
                v-model="account.username"
                @input="form?.clearValidate()"
                :prefix-icon="User"
                autocomplete="username"
                maxlength="64"
                autofocus
                placeholder="请输入账号"
              />
            </el-form-item>
            <el-form-item
              label="密码"
              prop="password"
              :rules="{ required: true, message: '请输入密码。', trigger: 'blur' }"
            >
              <el-input
                id="access-password"
                v-model="account.password"
                @input="form?.clearValidate()"
                :prefix-icon="Lock"
                type="password"
                show-password
                :autocomplete="mode === 'setup' ? 'new-password' : 'current-password'"
                :placeholder="mode === 'setup' ? '请设置密码' : '请输入密码'"
              />
            </el-form-item>
            <el-form-item
              v-if="mode === 'setup'"
              label="确认密码"
              prop="repeat"
              :rules="{ validator: checkRepeat, trigger: 'blur' }"
            >
              <el-input
                id="access-confirm"
                v-model="account.repeat"
                @input="form?.clearValidate()"
                :prefix-icon="Lock"
                type="password"
                show-password
                autocomplete="new-password"
                placeholder="请再次输入密码"
              />
            </el-form-item>
            <el-alert v-if="error" id="access-error" type="error" :closable="false" :title="error" />
            <el-button type="primary" native-type="submit" :loading="busy">
              {{ mode === 'setup' ? '创建并登录' : '登录' }}
            </el-button>
          </el-form>
        </template>
        <p v-else-if="mode === 'loading'" role="status">正在读取登录状态…</p>
        <template v-else>
          <h2>{{ mode === 'remote' ? '等待初始化' : '工作台暂时无法连接' }}</h2>
          <p>
            {{
              mode === 'remote'
                ? '请先在服务所在电脑上通过本机地址创建账号，再回到这里登录。'
                : '请检查服务是否已启动。'
            }}
          </p>
          <el-button v-if="mode === 'remote'" type="primary" @click="openLocalSetup">
            在服务所在电脑上打开初始化地址
          </el-button>
          <el-button @click="checkSession">重试</el-button>
        </template>
      </div>
    </section>
  </main>
</template>
