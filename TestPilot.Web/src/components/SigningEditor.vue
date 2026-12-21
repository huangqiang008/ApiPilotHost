<script setup lang="ts">
import { ref, watch } from 'vue'
import { ElButton, ElCheckbox, ElFormItem, ElInput, ElSwitch } from 'element-plus'
import { checkSigning } from '../api/environments'
import { exampleScript, cloudScript, type SigningDraft } from '../utils/signing'
import { confirmAction } from '../composables/useNotifications'

const props = defineProps<{ draft: SigningDraft; saved: boolean }>()
const preview = ref<Record<string, string>>()
const error = ref('')
const checking = ref(false)
let version = 0
watch(
  () => [props.draft, props.draft.script, props.draft.enabled] as const,
  ([draft, script, enabled], _, onCleanup) => {
    version++
    preview.value = undefined
    error.value = ''
    checking.value = false
    if (!enabled) return
    draft.headerNames = []
    const current = version
    const timer = setTimeout(async () => {
      try {
        const names = await checkSigning(script, true)
        if (current === version) draft.headerNames = Object.keys(names)
      } catch (e) {
        if (current === version) error.value = (e as Error).message
      }
    }, 450)
    onCleanup(() => clearTimeout(timer))
  },
)
async function sample(cloud: boolean) {
  const d = props.draft
  if (
    d.script.trim() &&
    d.script !== exampleScript &&
    d.script !== cloudScript &&
    !(await confirmAction('载入示例将替换当前脚本和签名路径。', '载入示例'))
  )
    return
  d.script = cloud ? cloudScript : exampleScript
  d.pathPrefix = cloud ? '/YunKu/OpenApi' : '/'
  d.excludedSuffix = cloud ? '/YunKu/OpenApi/Common/Health' : ''
}
async function test() {
  const current = version
  error.value = ''
  checking.value = true
  preview.value = undefined
  try {
    const result = await checkSigning(props.draft.script)
    if (current === version) {
      preview.value = result
      props.draft.headerNames = Object.keys(result)
    }
  } catch (e) {
    if (current === version) error.value = (e as Error).message
  } finally {
    if (current === version) checking.value = false
  }
}
</script>
<template>
  <section class="signing">
    <div class="sign-title">
      <h3>动态签名</h3>
      <el-switch id="env-signing" v-model="draft.enabled" active-text="发送前运行脚本" />
    </div>
    <p v-if="saved && !draft.enabled" class="muted">关闭并保存后将清除脚本和签名密钥。</p>
    <template v-if="draft.enabled">
      <div class="sign-paths">
        <el-form-item label="签名路径前缀">
          <el-input id="env-signing-prefix" v-model="draft.pathPrefix" placeholder="/" />
          <small class="muted">匹配该路径和子路径，/ 表示全部。未登录步骤跳过签名。</small>
        </el-form-item>
        <el-form-item label="排除路径后缀（可选）">
          <el-input
            id="env-signing-exclude"
            v-model="draft.excludedSuffix"
            placeholder="如 /health"
            clearable
          />
        </el-form-item>
      </div>
      <div class="sign-title">
        <strong>请求头脚本 · JavaScript</strong>
        <el-button link type="primary" @click="sample(false)">多请求头示例</el-button>
        <el-button link type="primary" @click="sample(true)">云库示例</el-button>
      </div>
      <p class="muted">
        最后用 return 直接返回对象。键是自定义请求头名称，值由脚本计算。每次发送时覆盖同名步骤头。
      </p>
      <el-input
        id="env-signing-script"
        v-model="draft.script"
        type="textarea"
        :rows="9"
        class="code"
        spellcheck="false"
        maxlength="16000"
      />
      <p v-if="draft.headerNames.length" class="generated">自动生成 {{ draft.headerNames.join('、') }}</p>
      <p v-if="error" role="alert" class="sign-error">{{ error }}</p>
      <details>
        <summary>可用变量和函数</summary>
        <p>
          <code>timestamp</code>
          为 Unix 秒数，
          <code>Date.now()</code>
          为毫秒数，
          <code>nonce</code>
          为本次请求的随机字符串。
        </p>
        <p>
          <code>request</code>
          提供 method、url、path、query（不含 ?）、headers（小写键）、contentType 和 body（文本，文件及
          multipart 为空串）。
        </p>
        <p>
          <code>env.appId</code>
          等可读取环境变量。
          <code>secret</code>
          对应下方密钥。
        </p>
        <p>
          <code>md5(text)</code>
          、
          <code>sha256(text)</code>
          、
          <code>hmacSha256(key, text)</code>
          输出小写十六进制，
          <code>base64(text)</code>
          使用 UTF-8。
        </p>
      </details>
      <div class="sign-title">
        <el-button id="env-signing-test" :loading="checking" @click="test">试运行脚本</el-button>
        <small class="muted">使用模拟 POST /orders?page=1、样例密钥和环境变量，不调用业务接口。</small>
      </div>
      <dl v-if="preview" id="env-signing-preview">
        <template v-for="(value, name) in preview" :key="name">
          <dt>{{ name }}</dt>
          <dd>{{ value }}</dd>
        </template>
      </dl>
      <el-form-item
        :label="
          draft.script === exampleScript || draft.script === cloudScript
            ? '签名密钥（当前示例需要）'
            : '签名密钥（仅脚本需要时填写）'
        "
      >
        <el-input
          id="env-signing-secret"
          v-model="draft.secret"
          type="password"
          :disabled="draft.clearSecret"
          autocomplete="new-password"
          :placeholder="draft.hasSecret ? '已配置，留空沿用原密钥' : '脚本通过 secret 读取'"
        />
        <el-checkbox v-if="draft.hasSecret" v-model="draft.clearSecret">清除已保存的密钥</el-checkbox>
        <small class="muted key-note">
          脚本可读取请求内容和密钥，请只使用可信脚本。脚本可回显，勿写入凭据。密钥在数据库明文保存，页面不回显。
        </small>
      </el-form-item>
    </template>
  </section>
</template>
<style scoped>
.signing {
  min-width: 0;
  margin-bottom: 18px;
}
.key-note {
  flex-basis: 100%;
  line-height: 1.6;
  margin-top: 4px;
}
.sign-title {
  display: flex;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
  margin: 10px 0;
}
.sign-title h3,
.sign-title .el-button {
  margin: 0;
}
.sign-paths {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(260px, 100%), 1fr));
  column-gap: 16px;
}
.signing p,
details {
  font-size: 13px;
  line-height: 1.6;
  margin: 6px 0;
  overflow-wrap: anywhere;
}
summary {
  cursor: pointer;
  color: var(--el-color-primary);
}
.generated {
  color: var(--el-color-success-dark-2);
}
.sign-error {
  color: var(--el-color-danger);
}
dl {
  display: grid;
  grid-template-columns: minmax(80px, 25%) 1fr;
  gap: 6px 12px;
  font: 13px/1.5 monospace;
  overflow-wrap: anywhere;
  background: var(--el-fill-color-light);
  padding: 12px;
  border-radius: 6px;
}
dd {
  margin: 0;
}
.signing :deep(textarea) {
  font:
    13px/1.65 Consolas,
    monospace;
}
</style>
