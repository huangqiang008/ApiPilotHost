# TestPilot AI 计划生成、单条与批量执行

[全部图示](./index.html) · [查看 Archify 交互流程图](./AI计划执行流程.html) · [编辑图源](./AI计划执行流程.workflow.json)

AI 根据业务目标编排计划。页面和 MCP 共用 C# 执行器，按保存的步骤发送 HTTP 请求、判断结果并生成报告。已有计划可以直接复用，执行器运行期间无需调用大模型。

## 从目标到单条执行

1. **编排计划。** 智能体调用 `testpilot_get_plan_context`，结合接口定义、需求、源码或测试用例，为一个业务场景设计步骤、输入、提取规则、断言和必要的清理操作。通过 `testpilot_save_plans` 保存。到这里还没有请求业务接口。
2. **准备输入。** 在“AI 计划”里核对步骤，选择环境，补齐参数、文件和需要的角色凭据。不同步骤可以使用不同角色。标记为 `anonymous` 的步骤不携带环境认证。
3. **选择执行入口。** 页面先保存输入并检查就绪状态，用户确认目标地址后发起 `POST executions`。通过 MCP 执行时，先用 `testpilot_validate_plan` 核对目标，在用户明确要求执行后，用返回的项目 ID 和执行版本连同计划 ID 调用 `testpilot_execute_plan`。
4. **预检并启动。** 两个入口都调用 `TestPilotExecutions.StartAsync`。后端核对项目和版本，检查接口、参数、文件、变量、角色和断言。预检失败会返回原因，不发送业务请求。通过后创建后台任务并返回 `executionId`。关闭页面不会停止任务。
5. **逐步执行。** 后端使用启动时的工作区快照，优先采用步骤保存的接口定义。请求前替换变量、绑定认证并组装请求。响应返回后，先用进入该步时已有的变量计算断言，再提取响应值供后续步骤使用。配置了 GET 轮询时，只发布达到目标状态的最后一次响应值。

## 批量执行如何复用单条流程

图中有两层循环。第 04 行的“准备下一步”在同一条计划内传递变量。第 05 行的“取下一条计划”回到共用执行器，使用下一条计划自己的输入、环境和变量。

1. **选择计划。** 在页面“批量执行”中选择 1–50 条已就绪计划。执行顺序以确认框的列表为准，勾选先后不影响顺序。MCP 的 `testpilot_execute_plan` 每次只接收一个计划 ID。
2. **整批预检。** 页面提交 `kind=batch`、项目 ID、版本和有序的计划 ID 列表。服务端核对版本并重新检查每一条计划。只要其中一条未就绪，整批都不会发出业务请求。
3. **顺序执行。** 预检通过后，整批共用一个后台任务 ID。`TestPilotSuites` 按顺序逐条调用 `TestPilotRunner.RunPreparedAsync`。每条计划独立保存报告，批次通过 `RunId` 关联这些报告。
4. **汇总结果。** 一条计划执行失败后，继续下一条。主动停止时请求取消当前操作，剩余计划标记为取消，不再启动。取消优先于已有失败。未取消的批次只有在所有计划通过时才算通过。

例如，选择 A、B、C 三条计划。如果 B 在启动前缺少必填文件，整批无法启动。如果 B 在运行时断言失败，C 仍会执行。三条都执行完后会有三份单条报告和一份批次报告，批次结果为失败。

## 新增产品后如何复用 ID

假设新增响应为 `{"code":200,"data":{"id":10086}}`。后续操作依赖这个 ID，因此示例将它们编排在同一条计划内。拆成多条计划加入同一批次时，后面的计划无法直接读取前一条提取的 `productId`。实际字段与预期由业务接口契约决定。

| 步骤 | 输入或变量来源 | 检查与提取 |
| --- | --- | --- |
| 新增产品 | 用户填写产品名 | 检查新增成功，从 `$.data.id` 提取 `productId` |
| 查询产品 | `{{productId}}` 替换为 `10086` | 核对名称与新增时一致 |
| 修改产品 | 同一 ID 和新名称 | 检查修改成功 |
| 再次查询 | 同一 ID | 核对返回的新名称 |
| 删除产品 | 同一 ID | 检查删除成功。若希望前面失败后仍尝试删除，可将该步标为 `alwaysRun` |
| 验证删除 | 同一 ID | 按接口约定检查产品已不存在 |

步骤要求提取的字段缺失或为 JSON null 时，该步失败。非 2xx 响应只有命中明确的 HTTP 状态码等值断言，且其他断言全部通过，才有可能通过。例如，若接口约定删除后查询返回 404，计划应明确断言 404。

## 失败、停止与报告

| 情况 | 后端行为 |
| --- | --- |
| 步骤失败 | 跳过本计划后续普通步骤，继续尝试标为 `alwaysRun` 的步骤。清理成功也保留原失败结果 |
| 用户主动停止 | 请求取消当前操作，停止后续请求，包括清理。远端已经发生的变更不会自动回滚 |
| 批次执行中停止 | 保留已完成计划的报告，未启动的计划仅在批次中标为取消 |

在页面“执行记录”查看结果，或通过 `testpilot_execution` 按任务 ID 查询进度、按运行 ID 读取报告。若需要调整失败步骤，可让智能体根据报告修订计划，重新校验后再执行。

默认项目数据位于服务内容根目录下的 `data/<项目目录>/`。计划保存在 `plans.json`，任务、单次报告、批次报告和最新结果分别写入 `reports/` 下的 `executions.json`、`runs.json`、`suite-runs.json` 和 `latest.json`。若指定了 `TESTPILOT_DATA_DIR`，项目数据改存到该目录下的 `data/`。Vue 预览服务使用独立的 `test-output/vue-sidecar/preview-data/`。

## 当前实现入口

| 环节 | 源码 |
| --- | --- |
| 生成与保存 | [计划上下文和保存](../../TestPilot.Api/Services/Plans/Generation/PlanGenerationService.cs) · [MCP 工具定义](../../TestPilot.Api/Services/Mcp/Tools/ToolCatalog.cs) |
| 启动与停止 | [页面确认](../../TestPilot.Web/src/views/PlanEditor.vue) · [网页控制器](../../TestPilot.Api/Controllers/ExecutionController.cs) · [MCP 分派](../../TestPilot.Api/Services/Mcp/Tools/McpToolDispatcher.cs) |
| 预检和后台调度 | [任务服务](../../TestPilot.Api/Services/Executions/TestPilotExecutions.cs) · [计划校验](../../TestPilot.Api/Services/Executions/Engine/TestPilotValidator.cs) |
| 批量选择和调度 | [页面选择与执行顺序](../../TestPilot.Web/src/views/Batch.vue) · [整批预检、逐条执行与汇总](../../TestPilot.Api/Services/Executions/TestPilotSuites.cs) |
| 请求与结果判断 | [步骤循环](../../TestPilot.Api/Services/Executions/Engine/TestPilotRunner.cs) · [HTTP 请求和断言](../../TestPilot.Api/Services/Executions/Engine/TestPilotRequestBuilder.cs) · [轮询及变量提取](../../TestPilot.Api/Services/Executions/Engine/TestPilotPolling.cs) |
| 文件存储 | [数据目录](../../TestPilot.Api/Options/TestPilotRuntimeSettings.cs) · [报告文件映射](../../TestPilot.Api/Repositories/Storage/TestPilotStore.Attachments.cs) |

**关联图**　[06 参数准备与身份认证](./06-参数准备与身份认证.html) · [08 执行结果与报告统计](./08-执行结果与报告统计.html)

> 源码基准为 2026 年 12 月 16 日工作区，包含未提交改动。图中引用使用独立的本地校验快照 `3b8dbeae95`，项目基线为 `8035640`。
