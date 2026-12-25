<script setup lang="ts">
import { ref, reactive } from 'vue'
import { ElButton, ElForm, ElFormItem, ElInput, ElSelect, ElOption } from 'element-plus'
import { useWorkbench } from '../stores/workbench'
import { useNotifications } from '../composables/useNotifications'
import { modeText } from '../utils/display'
import EnvironmentOptions from '../components/EnvironmentOptions.vue'
const { toast } = useNotifications()
const wb = useWorkbench()
const form = reactive({
  mode: 'selfTest',
  environmentId: wb.workspace.environments[0]?.id,
  goal: '',
  material: '',
})
const prompt = ref('')
// 只生成给调用方智能体的任务描述。保持集成测试边界及“先保存不要执行”约束。
function build() {
  const { mode, environmentId } = form,
    goal = form.goal.trim(),
    material = form.material.trim()
  if (!goal) throw Error('请填写简短测试目标')
  if (!environmentId) throw Error('请先在设置中配置执行环境')
  prompt.value = `为 TestPilot 项目“${wb.project?.name}”（projectId=${wb.workspace.projectId}）生成${modeText(mode)}集成测试计划。目标：${goal}。\n能力边界：只设计公开HTTP接口的集成测试，验证业务流程及鉴权、数据库、存储、队列或外部服务交互；不生成纯函数、内部方法、mock隔离逻辑或简单字段空值/长度/类型穷举等单元测试。接口数量不是判断标准，单接口有明确集成价值也可纳入；保留有依据的代表性HTTP契约/权限/数据保护负例，不铺开简单参数组合。已有测例中的纯单元测试在generation.summary说明排除理由，不改原预期、不列为待补集成测试；全部不适用时保存plans=[]和范围摘要，不编造缺口。\n${material ? '资料与范围：' + material + '。\n' : ''}先用 testpilot_list_projects 核对项目，所有项目操作均传 project_id=${wb.workspace.projectId}，调用 testpilot_get_plan_context，generation_mode=${mode}，environment_id=${environmentId}，goal 使用上述目标。${mode === 'selfTest' ? '没有正式测例也继续，根据目标、需求/设计和相关源码推导场景。' : '先阅读已有测试用例，将带编号、版本及出处的内容通过 test_cases 或 test_case_files 传入；无法读取时明确告知，不猜测用例。'}\n阅读资料后将需求/设计摘录作为 reference_material，变更范围作为 changes 获取上下文。同一流程仅输入或期望不同，用 dataRowsVersion=1 和 dataRows 保存有依据的数据组，身份、验证或清理流程变化则拆分。完整保留准备、业务操作、验证与必要清理，未知预期保留待确认，优先用前序提取、按身份和状态精确查询、环境认证以及契约默认值消除手填参数。仅缺真实外部输入留 null，缺凭据不重复记为业务待确认。有待补参数时传 auto_prepare=true 和 preview_only=true 核对来源，再以 preview_revision 保存。把每条独立业务规则写入 generation.points，保留 id、title、expected、sourceIds，计划 checks 映射到具体步骤、组和从 0 开始的断言序号。能自动创建前置数据时用 POST 和 extract 传递新 ID，用 resource 声明保留或清理策略。保存 generation 范围、来源及缺口，每条计划保存 design 场景摘要和依据；使用 testpilot_save_plans 的 project_id/revision 原子保存，修改已有计划保留 ID。先保存不要执行，最后汇总场景、待补条件及未自动覆盖项。`
}
async function copy() {
  await navigator.clipboard.writeText(prompt.value)
  toast('任务描述已复制，交给已连接 MCP 的智能体')
}
</script>
<template>
  <h1>AI 辅助生成测试计划</h1>
  <p class="desc">
    仅生成通过 HTTP 接口执行的集成测试。没有正式用例也可以做开发自测。将下方任务描述交给已连接 MCP
    的智能体，生成后点击顶部“刷新”。
  </p>
  <el-form class="card" label-position="top" :model="form" @submit.prevent="build">
    <el-form-item label="生成方式">
      <el-select id="generation-mode" v-model="form.mode">
        <el-option value="selfTest" label="开发自测（无需正式用例）" />
        <el-option value="testCases" label="根据已有测试用例生成" />
      </el-select>
    </el-form-item>
    <el-form-item label="测试目标">
      <el-input
        id="generation-goal"
        v-model="form.goal"
        type="textarea"
        :rows="3"
        placeholder="例如：订单取消功能开发完成，检查主流程、状态限制、权限和重复操作"
      />
    </el-form-item>
    <el-form-item label="资料位置或说明（可选）">
      <el-input
        id="generation-material"
        v-model="form.material"
        type="textarea"
        :rows="3"
        placeholder="需求、设计、源码变更范围或已有用例的位置"
      />
    </el-form-item>
    <el-form-item label="执行环境">
      <el-select id="generation-environment" v-model="form.environmentId">
        <EnvironmentOptions :items="wb.workspace.environments" />
      </el-select>
    </el-form-item>
    <el-button id="build-generation-prompt" type="primary" native-type="submit">
      生成给智能体的任务描述
    </el-button>
    <div id="generation-prompt-output" v-if="prompt">
      <el-form-item label="任务描述">
        <el-input id="generation-prompt" type="textarea" :rows="9" readonly :model-value="prompt" />
      </el-form-item>
      <el-button id="copy-generation-prompt" @click="copy">复制任务描述</el-button>
    </div>
    <p class="muted">
      智能体使用自身模型阅读资料、分析源码并通过 MCP 保存计划。这里只准备任务描述，不启动业务测试。
    </p>
  </el-form>
</template>
