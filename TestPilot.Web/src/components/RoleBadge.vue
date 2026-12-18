<script setup lang="ts">
import { ElTag } from 'element-plus'
defineProps<{ role?: string }>()
</script>
<template>
  <el-tag v-if="role" class="auth-role">
    {{ role.toLowerCase() === 'anonymous' ? '未登录' : '角色：' + role }}
  </el-tag>
</template>
