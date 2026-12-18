<script setup lang="ts">
import { ElButton, ElDropdown, ElDropdownItem, ElDropdownMenu } from 'element-plus'
import { Delete, MoreFilled } from '@element-plus/icons-vue'

defineProps<{ id: string; label: string; directory?: boolean; disabled?: boolean }>()
defineEmits<{ select: [] }>()
</script>

<template>
  <el-dropdown
    :id="directory ? 'directory-actions' : 'detail-actions'"
    trigger="click"
    placement="bottom-end"
    :disabled="disabled"
    @command="$emit('select')"
  >
    <el-button
      :aria-label="directory ? '目录管理' : '当前项操作'"
      :icon="MoreFilled"
      :disabled="disabled"
      text
      class="bar-icon"
    />
    <template #dropdown>
      <el-dropdown-menu>
        <el-dropdown-item :id="id" :icon="Delete" class="danger-action" :disabled="disabled">
          {{ label }}
        </el-dropdown-item>
      </el-dropdown-menu>
    </template>
  </el-dropdown>
</template>
