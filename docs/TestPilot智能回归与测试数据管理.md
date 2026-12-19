# TestPilot 智能回归与测试数据管理

2026-12-18 · 对应本轮第一至第四阶段

升级服务后重新连接 MCP 客户端，检查 9 个工具的定义。网页提供分析结果和可复制的任务描述。语义分析、测试点设计及补测提案由已连接的智能体完成，无需单独配置模型服务。任务描述、保存计划和执行计划是三个独立操作。

| 在哪里操作 | 可以做什么 |
| --- | --- |
| 执行记录 → 版本对比、失败分析 | 复核同计划历史结果、失败断言、诊断和建议 |
| 总览 → 版本对比 | 按计划或批次比较结果 |
| 总览 → 变更影响 | 选择 Git 范围，复核候选接口和计划，进入批量预检 |
| 总览 → 测试数据管理 | 查看前置创建步骤、各组产生的资源、保留与清理状态 |
| AI 计划 → 准备生成计划、总览 → 功能测试点 | 生成带依据的测试点，查看验证通过率，追溯来源和报告 |
| 批次报告 → 测试覆盖度 | 核对未命中路径，交给智能体补测，复跑比较 |

## 1. 比较报告与分析失败

以下动作均通过 `testpilot_execution` 调用，需要传入当前 `project_id`。工具参数与计划内字段的大小写不同。

| action | 其他参数 | 返回结果或影响 |
| --- | --- | --- |
| `history` | 无 | 运行和批次列表 |
| `compare` | `baseline_id`，目标用 `run_id` 或 `batch_id`，可选 `ignore` | 同一计划的两次运行或两个已结束的批次 |
| `diagnose` | `run_id`，可选 `offset` | 每页 30 个失败步骤、规则分类、失败预期与实际值、诊断版本 |
| `record_diagnosis` | `run_id`、上一步的 `revision`、`diagnosis` | 保存当前诊断，版本过期须重读 |
| `impact` | `mode`、按需传 `from` 和 `to` | 文件、候选方法、接口、依据与计划预检结果 |
| `resources` | 无 | 计划中声明的准备步骤和保留报告内的资源 |
| `quality` | 可选 `generation_id` | 生成范围内的测试点、映射、证据及缺口 |
| `gaps` | `batch_id`，可选 `offset` | 每页 50 行未命中的源码或分支及上下文 |

```json
{
  "project_id": "local",
  "action": "compare",
  "baseline_id": "替换为基线运行ID",
  "run_id": "替换为目标运行ID",
  "ignore": ["traceId", "$.data.updatedAt"]
}
```

按计划 ID、组 ID、步骤 ID 对齐。可忽略最多 50 个响应属性名或完整路径，区分大小写。对比包括状态变化、HTTP 状态、断言预期和响应 JSON。耗时增加至少 100 毫秒且达到原值 1.5 倍时突出显示。至多返回 500 条差异，超限会标出截断。

“已修复”表示失败转为通过。先核对执行环境、数据基线、计划版本和组范围，再判断原因。普通执行没有构建证明，缺详情时只比较摘要。失败分析先展示规则初筛。智能体结合源码、需求、输入和报告复核后，可写入以下结构的脱敏结论。每项最多 2000 字。

```json
{
  "project_id": "local",
  "action": "record_diagnosis",
  "run_id": "替换为运行ID",
  "revision": "替换为diagnose返回的版本",
  "diagnosis": {
    "category": "测试数据待核对",
    "evidence": "第二组期望返回 43，实际返回 42，尚未核对原始记录。",
    "recommendation": "先核对创建步骤返回的 ID，再重跑第二组和完整计划。"
  }
}
```

## 2. 由 Git 变更选择回归范围

服务主机需能运行 Git，且项目已绑定可读的本地源码。工作区模式 `worktree` 比较 HEAD 与当前文件，含暂存、未暂存和未忽略的新文件。`commit` 用 `to` 指定提交，与第一父提交比较。`range` 比较 `from` 和 `to` 两个本地版本。读取期间不切换工作区。

```json
{"project_id":"local","action":"impact","mode":"range","from":"main","to":"feature/catalog"}
```

工具通过 C# 语法树跟踪类型名、接口和基类引用，推荐相关控制器下的接口及已有计划。推荐覆盖整个控制器，方法清单供人工核对。同名类型、跨目录引用、动态调度及配置变更可能造成误报或遗漏。历史同路径文件的分支命中只适用于对应采集批次。无映射的文件和接口需要复核。勾选计划后进入批量预检，核对目标再执行。

## 3. 随测试准备和清理数据

以下是计划的局部示例。按真实接口替换路径和字段，并保留业务成功断言。在字符串参数值中使用 `{{runKey}}` 区分每次运行和数据组。创建成功后提取 ID，中间的业务步骤引用该 ID。

```json
{
  "parameters": [
    {"name":"label","type":"string","description":"测试分类名","value":"test-{{runKey}}"}
  ],
  "steps": [
    {
      "id":"seed","name":"新建测试分类","apiId":"POST:/Test/create",
      "input":{"body":{"name":"{{label}}"}},
      "assertions":[{"kind":"httpStatus","operator":"equals","expected":200}],
      "extract":[{"name":"newId","jsonPath":"$.id"}],
      "resource":{"name":"测试分类","idVariable":"newId","policy":"manual","cleanupStepId":"remove"}
    },
    {
      "id":"read","name":"核对分类","apiId":"GET:/Test/read",
      "input":{"query":{"id":"{{newId}}"}},
      "assertions":[{"kind":"jsonPath","path":"$.id","operator":"equals","expected":"{{newId}}"}]
    },
    {
      "id":"remove","name":"清理本组分类","apiId":"DELETE:/Test/remove","alwaysRun":true,
      "input":{"query":{"id":"{{newId}}"}},
      "assertions":[{"kind":"httpStatus","operator":"equals","expected":200}]
    }
  ]
}
```

- `keep` 保留，省略清理步骤和 `cleanupStepId`。
- `manual` 登记并跳过清理步骤。在网页核对环境、接口、ID 和资源归属后逐条确认。MCP 的 `resources` 只查询。
- `always` 在同组运行至对应清理步骤时自动尝试，前面的业务校验失败仍可清理。用户取消后停止后续请求。

只为确定会新建独立资源的 POST 声明 `resource`。创建步骤须有明确的 2xx 状态断言，提取唯一的非凭据 ID。清理步骤绑定独立的 DELETE 或 POST，只接收一个从本组提取的路径、查询或正文字段。创建失败、ID 无效、清理中断等情况需要人工核实。计划、接口快照或环境变化后会限制手动清理。成功清理表示 HTTP 成功且清理断言通过。工作台无法判断业务接口是否复用了旧记录，也不会额外发请求证明所有权或验证删除结果。请在删除计划、清理历史或切换环境前处理待清理项。

## 4. 从功能测试点追溯到补测

用 `testpilot_get_plan_context` 读取项目、目标和来源，再用 `testpilot_save_plans` 保存完整生成记录及计划。保留 `generation.sources` 和各计划的 `design`。以下片段分别追加到生成记录和计划中。

```json
{
  "points": [
    {"id":"P1","title":"按 ID 读回新建分类","expected":"返回创建时的 ID","sourceIds":["R1"]}
  ]
}
```

```json
{
  "checks": [
    {"pointId":"P1","stepId":"read","assertionIndex":0}
  ]
}
```

每次最多 300 个测试点，每条计划最多 500 个映射。来源 R1 必须存在。断言从 0 编号，公共断言在前，组断言在后。指定 `rowId` 可定位某个组，省略时将公共断言应用到所有启用组。

默认选择最近一次含测试点的生成记录。已关联数统计有映射的点。验证通过率以本次生成的全部测试点为分母，要求每个映射均有当前版本最近一次完整运行的通过证据。仅重跑失败组不会替代完整结果。未关联、条件不足、版本变化和详情过期均单列。这个比例只描述指定生成范围，与代码分支覆盖率分开统计。

### 采集后的补测流程

1. 读取 `quality` 和 `gaps`，核对需求、代码、接口及原始组，列出触发条件、预期、前置数据及副作用。不可从公开接口触发的分支保留说明。
2. 取得最新计划上下文。在完整保存请求中加上 `"preview_only":true` 和 `"supplement_batch_id":"采集批次ID"`。预览返回 `saved:0`、`previewRevision` 和变更清单。检查重复输入、相似流程和断言。
3. 基于采集批次更新旧计划时，原版本、接口快照、环境、公共参数、步骤、原有组和映射须保留。可追加组和映射。原计划没有组时需用启用的空覆盖组保留默认场景。流程有变化时另建计划。
4. 用户确认后，保持其余载荷不变，删除 `preview_only`，传入 `preview_revision`，值取刚才的 `previewRevision`。内容更改后重新预览，版本冲突后重取上下文。
5. 重新预检并执行采集，在相同构建和数据基线上核对新增、丢失及仍未命中的分支。预览和保存不会启动执行。

## 存储与验证

计划的步骤、资源策略和映射随计划 JSON 附件保存。测试点和依据随生成记录 JSON 附件保存。数据库 `av_execution_scope` 的范围 JSON 保存资源状态和诊断，并关联保留的运行。报告和采集详情采用已有附件机制。Git 推荐与比较结果按需计算。备份时同时保留数据库和服务端 `data/` 目录。

- [契约测试](../tests/AiContract/RegressionChecks.cs) 使用模拟 HTTP 和临时 Git 仓库，检查资源绑定、清理、重复请求、版本变化、对比和推荐。
- [浏览器回归](../tests/groups-workbench.cjs) 使用本机测试服务验证诊断、映射、版本对比和 Git 面板。资源管理页面取消清理时未发送删除请求，确认后只发送一次，随后 MCP 查询返回已清理。
- [采集与补测测试](../tests/AiContract/CoverageBatchChecks.cs) 验证缺口查询、跨批次对比、预览不写入、重复输入、原组保护、旧预览拒绝和确认追加。隔离样例两批的 Query 分支从 1/2 到 2/2，整个程序集从 2/6 到 3/6。第三组在两批采集后追加，未计入上述增量。
- [构建与回归命令](../README.md) · [采集前提和复现方式](TestPilot多组数据与覆盖率验收.md)

测试使用隔离 SQLite 和样例服务。业务数据库、真实业务服务及外部模型效果尚未实测。本轮不含定时执行、CI/CD 和质量趋势。
