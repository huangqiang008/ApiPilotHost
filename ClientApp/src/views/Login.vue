<script setup lang="ts">
import { ElButton, ElInput } from 'element-plus'
import { ref } from 'vue'
const password = ref(''),
  error = ref(''),
  busy = ref(false)
async function login() {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try {
    const response = await fetch('/access/login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ password: password.value }),
    })
    if (!response.ok) throw Error((await response.json()).error || '登录失败')
    password.value = ''
    location.replace('/')
  } catch (e) {
    error.value = e instanceof Error ? e.message : '登录失败'
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <main class="access-login">
    <section class="card">
      <h1>ApiVerify</h1>
      <p>输入工作台访问密码，连接此局域网工作台。</p>
      <form id="access-login" @submit.prevent="login">
        <label>
          访问密码
          <el-input
            id="access-password"
            v-model="password"
            type="password"
            autocomplete="current-password"
            required
            maxlength="1024"
            autofocus
          />
        </label>
        <p id="access-error" class="fail" role="alert">{{ error }}</p>
        <el-button type="primary" native-type="submit" :disabled="busy">登录</el-button>
      </form>
      <p class="muted">请向工作台启动者获取密码。</p>
    </section>
  </main>
</template>
