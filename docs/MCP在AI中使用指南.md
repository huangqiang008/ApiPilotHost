# ApiPilot MCP 在 AI 中使用指南

本文介绍如何让 Codex、Claude Desktop 或 Cursor 通过 MCP 使用 ApiPilot：扫描项目接口、补充接口说明、生成测试计划以及执行和查看结果。示例以 Windows 和 Codex 为主，其他客户端的操作方式相同，连接配置格式不同。

## 一、先连接，再准备项目

连接 MCP 不要求先准备业务项目或启动业务服务。只有扫描源码、生成针对业务的计划和执行请求时，才需要准备对应内容。

### 1. 启动 ApiPilot

在 PowerShell 中执行：

```powershell
cd F:\AI\ApiPilotHost
powershell -NoProfile -File .\Start-ApiPilot.ps1
```

打开 [ApiPilot 工作台](http://127.0.0.1:17881)，使用期间保持服务运行。需要 .NET 10 SDK。若工作台已经在运行，可以直接打开页面。

### 2. 启用 MCP 并配置 AI 客户端

1. 在工作台左侧点击「MCP」。
2. 点击「启用并生成配置」，选择 **Codex（TOML）**、Claude Desktop 或 Cursor 对应格式并复制。
3. 将生成的配置加入所用客户端的 MCP 配置中。Codex 的用户配置文件通常是 `%USERPROFILE%\.codex\config.toml`，将内容追加到现有文件，保留其他配置。
4. 重新加载客户端的 MCP 连接；如果没有生效，重新打开客户端或新建聊天。

配置由工作台按当前运行路径和端口生成，不要照搬其他机器上的可执行文件路径。MCP 使用本机 HTTP 端点和 `--mcp-stdio` 桥接，**无需 MCP 令牌**。旧配置即使含有令牌，新版服务也不再检查它。

Codex 可在 PowerShell 中查看是否已登记：

```powershell
codex mcp list
```

列表中应有 `apipilot-local`。这只说明配置已登记；还需让 AI 调用工具，才能确认当前聊天连接可用。可以发送：

> 请使用 ApiPilot MCP 列出当前项目的接口和环境，只查询，不执行接口。

如果项目还没有接口，返回空列表也不一定是连接失败。工作台的默认项目首次启动可能载入随项目提供的无纸化系统文档；它并不代表当前 Codex 聊天所在的项目。

## 二、扫描项目接口

### 直接让 AI 扫描项目根目录

在 Codex 中打开目标项目后，可以说：

> 请使用 ApiPilot MCP 扫描当前项目根目录。请把当前项目的绝对路径传给扫描工具，完成后列出实际扫描的 Web 项目、接口数量、失败项目和扫描限制。

也可以明确指定路径：

> 请使用 ApiPilot MCP 扫描 `E:\GitLab\application\modelformatconversion\webapi`，列出找到的 Web 项目和接口。不要执行业务请求。

AI 应调用 `apipilot_scan_current_openapi`，将绝对路径作为 `source_path`。例如，工具参数为：

```json
{
  "source_path": "E:\\GitLab\\application\\modelformatconversion\\webapi"
}
```

你不需要手写 JSON；通常用自然语言交代路径即可。省略路径时，扫描器使用**工作台当前项目绑定的源码路径**，不会自动读取 Codex 聊天所在目录；未绑定时会报错。

扫描器查找根目录下声明为 `Microsoft.NET.Sdk.Web` 的项目并分别处理。结果包含实际项目文件、直接项目引用、扫描到的控制器源码文件、接口新增／更新数量和项目级失败原因。多个 Web 项目分别保存，最后成功的项目成为工作台当前项目；后续查询、生成计划和执行默认针对工作台当前项目。需要操作另一个项目时，请先在工作台顶部切换，并让 AI 再核对接口。

扫描会对目标项目执行 `dotnet build --no-restore`，因此目标项目需要先还原依赖；构建可能运行项目自定义构建目标，并更新目标项目的 `bin/obj`。扫描器不调用业务程序入口或控制器动作，但它没有执行目标项目的完整启动过程。动态注册接口、Minimal API、外部程序集控制器和条件化配置等可能遗漏；扫描数量不能单独证明全部接口已覆盖。可要求 AI 对照源码和目标服务生成的 OpenAPI 文档核查。

### 已有 OpenAPI 文档

如果已有 OpenAPI 3 JSON，可以在工作台「APIs」中点击「导入 OpenAPI」，然后让 AI 列出接口。页面上的「同步项目文档」是重新读取现有文档，不等于扫描当前 Codex 项目源码。MCP 当前没有导入指定 OpenAPI 文件的专用工具。

## 三、查询接口

扫描或导入后，可以直接提问：

> 使用 ApiPilot MCP 列出当前项目所有接口，按分组显示 HTTP 方法和路径。

> 找出与登录、认证或 token 相关的接口，并说明每个接口需要的参数和返回字段。

> 查看 `GET:/ModelFormat/FormatConvert/TaskQuery` 的接口详情，列出请求参数、返回结构和已有备注；不发送请求。

AI 通常先调用 `apipilot_list_apis` 搜索，再用 `apipilot_get_api_detail` 查询单个接口。搜索支持关键词、分组和数量限制；单次最多返回 200 条。接口详情来自工作台中已保存的文档与备注，源码中未能识别或文档未声明的内容可能缺失。

## 四、让 AI 补充接口和字段说明

先扫描并切换到目标工作台项目，再对 AI 说：

> 使用 ApiPilot MCP，根据当前项目源码补充全部接口、请求参数和返回字段中缺失的说明。逐个处理全部接口，只保存有源码证据的说明；无法确认的留空，最后汇报已补充、未补充和失败的接口。

默认由当前 AI 客户端分析，无需在工作台「设置」中另配 AI 密钥。通常流程是：

1. `apipilot_complete_descriptions` 返回任务清单。返回 `completed:false` 或任务清单，**不代表已经完成**。
2. AI 按清单逐个调用 `apipilot_get_description_context`，读取缺失字段、相关源码和版本标识。
3. AI 根据源码生成说明，调用 `apipilot_save_descriptions` 保存，并提供对应源码原文作为证据。
4. 继续处理其余接口，最后报告保存结果和无法确认的内容。

该功能只补缺失说明，AI 内容标记为 `[AI 推断]`，证据不足时应留空；它不会凭空补出未知的响应结构。源码或接口发生变化后需要重新获取上下文。说明保存到工作台，不修改业务源码；推断内容仍需结合业务核验。

如果明确要求使用工作台中另行配置的 AI 服务，可以让 AI 使用 `use_configured_ai:true`。这种方式需要工作台配置模型、HTTPS 地址和密钥，并会将相关源码片段发送给配置的服务。

## 五、让 AI 生成测试计划

### 1. 先配置环境

在工作台顶部点击「环境配置」，填写业务服务地址、需要的公共请求头和变量。默认地址 `http://localhost:8001` 只是默认值，需要改成实际环境。计划设计可以先进行；真正执行前必须确保目标服务、认证和测试数据可用。

可以让 AI 先查询环境：

> 使用 ApiPilot MCP 列出当前项目的环境名称、地址和可用变量名，不要执行接口。

`apipilot_list_environments` 不返回环境变量值。MCP 当前没有编辑环境的专用工具，需在工作台页面配置。

### 2. 从源码生成

> 使用 ApiPilot MCP，基于当前项目源码和已扫描接口生成冒烟测试计划。按实际业务场景分别保存，包含前置条件、接口步骤、断言和清理；缺少数据或预期的地方标明待补。生成后汇报各计划和未覆盖项，**不要执行**。

默认工作流由当前 AI 客户端分析：先调用 `apipilot_generate_plan` 获取源码、接口和环境上下文，再根据上下文生成计划，最后调用 `apipilot_create_plans` 整批校验并保存。工具返回上下文并不等于计划已经生成或保存，应该查看最终保存结果。

### 3. 按已有测例生成

> 使用 ApiPilot MCP 根据当前项目的 `testcases/query.md` 生成查询场景计划，按测例保留前置条件、输入、步骤和预期，保存后展示计划，不要执行。

也可以把测例直接粘贴到聊天里。测例文件支持 UTF-8 的 `.txt`、`.md`、`.json`、`.csv`、`.tsv`、`.feature`、`.http`、`.cs`；相对路径基于绑定源码目录。Excel、Word、PDF 测例需先转为支持的文本格式。

如果让工作台配置的 AI 服务生成，才需要显式使用 `use_configured_ai:true` 和工作台 AI 设置。无论采用哪种方式，生成和保存计划都不会自动发送业务接口请求。

### 4. 检查计划

> 列出刚生成的计划，逐条说明执行环境、步骤、请求输入、提取变量、断言，以及待补参数和人工环节；暂时不要执行。

也可以在工作台「AI 计划」中打开、修改并保存计划。保存计划不发送业务请求。AI 可通过 `apipilot_list_plans` 和 `apipilot_get_plan` 读取计划，通过 `apipilot_validate_plan` 检查执行条件。

**保存成功不代表可执行。** 缺少场景参数或存在人工环节时，计划可以保留，但执行前校验会阻止自动执行；需要按提示补齐或处理。环境公共请求头会随请求发送，设计未认证测试时应考虑这一点。

## 六、执行计划并查看结果

确认服务地址、认证、数据和计划内容后，明确提出执行请求，例如：

> 请先校验“查询任务冒烟测试”计划；如果校验通过，就执行该计划。完成后说明每一步的状态、断言和失败原因。

AI 使用 `apipilot_execute_plan` 执行已保存的计划，然后用 `apipilot_get_run_result` 查询结果。执行会向配置的业务服务发送**真实 HTTP 请求**，可能创建、修改或删除业务数据；请根据计划选择合适的测试环境。也可以在工作台「执行记录」查看报告。

测试计划支持从前序响应提取变量，并在后续步骤使用 `{{变量名}}`。新生成的计划通常每条对应一个场景；场景中失败后跳过后续依赖步骤，其他计划需要分别执行。自动上传磁盘文件、循环、条件分支、并行和任意 JavaScript 脚本目前不支持，需要保留人工环节或采用其他方式处理。

## 七、MCP 功能速查

| 功能 | 工具 | 操作性质 |
|---|---|---|
| 扫描源码项目 | `apipilot_scan_current_openapi` | 构建目标项目并更新工作台接口 |
| 发起说明补充 | `apipilot_complete_descriptions` | 默认返回任务清单；显式配置工作台 AI 时会调用模型并保存 |
| 读取说明上下文 | `apipilot_get_description_context` | 读取缺失说明和源码 |
| 保存说明 | `apipilot_save_descriptions` | 更新工作台说明 |
| 查找接口 | `apipilot_list_apis` | 读取接口概要 |
| 查看接口 | `apipilot_get_api_detail` | 读取参数、响应和备注 |
| 查看环境 | `apipilot_list_environments` | 读取环境信息和变量名 |
| 查看计划列表 | `apipilot_list_plans` | 读取计划概要 |
| 查看计划 | `apipilot_get_plan` | 读取计划步骤和断言 |
| 保存单条计划 | `apipilot_create_plan` | 保存计划，不执行 |
| 批量保存计划 | `apipilot_create_plans` | 整批校验并保存，不执行 |
| 获取计划生成上下文 | `apipilot_generate_plan` | 默认返回上下文；显式使用工作台 AI 时可生成并保存 |
| 校验计划 | `apipilot_validate_plan` | 检查执行就绪情况 |
| 执行计划 | `apipilot_execute_plan` | 发送真实业务请求 |
| 查询结果 | `apipilot_get_run_result` | 查看脱敏后的运行报告 |

## 八、常见问题

**AI 说没有找到 ApiPilot 工具**：确认工作台正在运行、MCP 已启用，运行 `codex mcp list` 检查配置；重新加载 MCP 或新建聊天。若 `command` 指向的 exe 不存在，请在工作台重新生成配置。

**连接失败或 HTTP 401**：先确认当前运行的是新版服务，以及工作台 MCP 开关处于启用状态。旧版仍可能要求令牌；重启新版后重新连接。

**扫描到了别的系统**：明确给出 `source_path`，核对返回的项目文件路径。后续查询使用工作台当前项目，多个项目时检查顶部项目选择器。默认项目中的无纸化系统文档与当前聊天目录没有自动关联。

**找不到 Web 项目或构建失败**：确认路径指向正确的源码目录，项目使用 `Microsoft.NET.Sdk.Web`，并先还原目标项目依赖。按扫描结果中的具体项目和错误排查；部分项目失败时不要把其他项目成功当作全目录成功。

**没有找到可导入的 HTTP operation**：确认实际扫描的 `.csproj`、控制器及接口注册方式。入口程序集没有被 API Explorer 识别的控制器接口，或者接口依赖运行时注册，都可能出现此结果；结合源码和实际 OpenAPI 文档核对。

**结果里有接口，计划却不能执行**：查看校验返回的环境、待填参数、认证和人工环节。生成或保存成功不意味着业务服务已启动，也不意味着请求具备执行条件。

**本机访问范围**：当前版本只监听本机，启用 MCP 后不验证访问令牌；其他本机进程也能调用已启用的工具，包括执行已保存的计划。不使用时可在工作台「MCP」页面关闭。


## 新增：批量执行、扫描预览和项目迁移

1. 扫描前需要审查变更时，用 `apipilot_scan_current_openapi({source_path:"绝对路径",preview_only:true})`，检查 `projects[].changes` 与 `failures`；再调用 `apipilot_apply_scan({preview_id:"返回值"})`。目录与 `.csproj` 按相同源码身份复用项目。预览后项目变化会拒绝应用，需重新扫描。
2. 已生成计划可通过 `apipilot_save_suite({suite_id:"smoke",name:"冒烟",plan_ids:[...]})` 组成测试集；`apipilot_validate_suite` 先检查全部执行条件。参数留空或含人工环节时不得自动执行。
3. 人明确要求执行后，调用 `apipilot_start_execution({kind:"suite",target_id:"smoke"})`，或 kind=plan 运行单个计划。用返回ID调用 `apipilot_get_execution({execution_id:...})`；需要停止时调用 `apipilot_stop_execution`。停止不会回滚已发生的业务写入。旧同步执行工具仍可使用。
4. `apipilot_get_overview` 区分设计覆盖和实际通过；`apipilot_compare_runs({run_id:...,baseline_id:...})` 比较响应和耗时。受扫描影响的计划须先修改、复查，再用 `apipilot_review_plan` 采用最新定义；仅清标记不等于测试已通过。
5. 文件参数可声明 `type:"file",value:null`，由用户在页面选择文件后保存。GET轮询使用 `poll`，GET下载使用 `kind:"download"`；结构由实时 tools/list 的计划Schema提供。无法自动完成的其他环节继续保留 manual。
6. `apipilot_export_project({project_id:...})` 默认移除凭据和实际参数值。包含凭据导出需用户明确要求。导入先 `apipilot_preview_import({mode:"new"或"merge",backup:...})` 查看冲突，再用 `apipilot_apply_import({preview_id:...})` 应用。合并保留已有同ID数据，导入不执行业务请求。

所有工具继续复用当前智能体的 AI 能力，无需额外工作台模型密钥。实时状态只可在任务所属项目中读取；切换项目后需切回。页面设置页可打开已有任务，服务重启的未完成任务标记中断，不会自动再次发送请求。
