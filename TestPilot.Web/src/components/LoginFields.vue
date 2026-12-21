<script setup lang="ts">
import { ElButton, ElInput, ElFormItem } from 'element-plus'
import type { DebugField } from '../utils/apiDebug'
import { fieldKey, type Account } from '../utils/login'
defineProps<{ account: Account; fields: DebugField[]; busy: boolean }>()
defineEmits<{ test: [] }>()
</script>
<template>
  <div class="login-fields">
    <div class="actions">
      <strong>登录参数</strong>
      <el-button v-if="fields.length" link type="primary" @click="account.raw = !account.raw">
        {{ account.raw ? '使用字段表单' : '使用 JSON' }}
      </el-button>
    </div>
    <p v-if="account.saved" class="muted">已保存，全部留空沿用。修改时请重新填写该身份的全部登录参数。</p>
    <el-form-item v-if="account.raw || !fields.length" label="按 body、query、headers 分组">
      <el-input
        v-model="account.json"
        type="password"
        autocomplete="new-password"
        placeholder='{"body":{"username":"…","password":"…"}}'
        show-password
      />
    </el-form-item>
    <div v-else class="login-grid">
      <el-form-item v-for="f in fields" :key="fieldKey(f)" :label="f.name + (f.required ? ' *' : '')">
        <el-input
          v-model="account.values[fieldKey(f)]"
          :data-login-field="fieldKey(f)"
          :type="/pass|pwd|secret|key|token|密码/i.test(f.name) ? 'password' : 'text'"
          autocomplete="new-password"
          :placeholder="f.section + ' · ' + f.type"
        />
      </el-form-item>
    </div>
    <el-button :disabled="busy" @click="$emit('test')">测试登录</el-button>
  </div>
</template>
<style scoped>
.login-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(220px, 100%), 1fr));
  gap: 0 16px;
}
.login-fields {
  margin-bottom: 16px;
}
</style>
