# ApiPilot 本地工作台

独立实现的 **APIs + AI 执行计划 + MCP**。默认访问 http://127.0.0.1:17881 。暗色界面参考提供的截图，运行代码不依赖 APIPost。

## 启动

在本仓库根目录执行（需要 .NET 10 SDK）：

```powershell
powershell -NoProfile -File .\Start-ApiPilot.ps1
```

启动时自动读入本仓库的 `docs/api/openapi.json`。首次启动建立默认环境 `http://localhost:8001`，不会自动发送业务请求。

项目代码发生变化后，重新扫描控制器并启动：

```powershell
powershell -NoProfile -File .\Start-ApiPilot.ps1 -ScanProject
```

MCP 工具 `apipilot_scan_current_openapi` 接受 `source_path` 指定源码根目录或 Web 项目文件；省略时使用工作台当前项目绑定的源码目录，未绑定时返回错误。扫描器识别目录内的 `Microsoft.NET.Sdk.Web` 项目，逐个构建并导入独立工作台项目，返回项目路径、直接项目引用、各项目新增更新数及失败原因；最后成功的项目成为当前项目。扫描不调用 AI。页面的「同步项目文档」只重新加载现有 OpenAPI 文件。其他项目可通过「导入 OpenAPI」导入 OpenAPI 3 JSON。

智能体通过 MCP 补充说明时，不需要配置 API Pilot 的 AI 服务：以 `{}` 调用 `apipilot_complete_descriptions`，获取当前项目的全部接口任务清单（`completed:false`，返回清单不代表已经补充）。智能体应使用自身模型，按清单逐个调用 `apipilot_get_description_context`，传入 `api_id` 和清单中的 `project_id`，获取缺失字段、相关源码和版本标识；根据源码生成说明后，调用 `apipilot_save_descriptions`，传入 `project_id`、`api_id`、`revision` 和 `items`（每项包含目标 `id`、`description`、源码原文 `evidence`）。不需要用户逐个指定接口，客户端应继续处理直到遍历所有接口，失败继续并汇总已保存/未补充/失败项目。只有保存结果的 `added` 才计入完成数量。

证据不足的字段留空。保存只补充缺失说明并标记 `[AI 推断]`，证据须是源码片段中不少于 8 个字符的连续原文；接口或源码变化后需重新读取上下文。每个接口先读再保存，后续接口会复用共享模型已保存的说明；传入任务清单的项目 ID 可避免处理中切换项目导致范围变化。可选给 `apipilot_complete_descriptions` 传入 `api_id`，直接返回单个接口上下文。MCP 服务器提供源码与写回校验，实际语义分析由调用它的 AI 客户端完成。

同一次补充任务同时包含返回参数：逐个响应状态和媒体类型递归检查 `status/data`、嵌套对象、列表元素、字典值、引用模型及 `oneOf/anyOf/allOf` 分支。父级 data 已有“代码推断”说明时仍会检查子字段；扫描生成的 `code-assignment` 取值摘要可升级为 AI 业务说明，已有正式说明保留。返回结构需先通过源码扫描展开；此工具补说明，不凭空添加未知响应字段。调用 `{}` 即处理全项目，无需再单独启动“返回参数补充”。

只有显式设置 `use_configured_ai:true` 时，`apipilot_complete_descriptions` 才调用工作台配置的 HTTPS AI 服务、模型和密钥，逐个补充并保存当前项目全部接口，可选 `api_id`。这条兼容路径会向配置的服务发送相关源码片段；默认客户端路径不会由工作台另发 AI 请求。两种路径均不修改业务源码，AI 推断需要人工核验；重新扫描时尽量保留 AI 说明，正式文档说明优先。源码扫描可先调用 `apipilot_scan_current_openapi`。

扫描会执行目标项目的 `dotnet build --no-restore`，使用目标项目正常的构建输出，因此可能运行项目自定义构建目标并修改其 bin/obj；扫描器不调用目标程序入口或控制器动作。它使用入口程序集和 API Explorer，依赖运行时注册的接口、外部程序集中的控制器、条件化项目配置、Minimal API 等可能遗漏，不能保证完整覆盖；可用目标服务实际生成的 OpenAPI 文档补充。需要先还原目标项目依赖。

## 三个核心能力

### APIs

- 左侧「接口目录」旁的「清空接口」会在确认后删除当前项目的接口、备注、标签及模型。保留环境、执行计划及其接口快照、执行记录；重启后仍为空，可再导入文档或通过 MCP 扫描。
- 分组、搜索、参数、请求 schema、响应定义。
- 补充业务备注和标签，供 AI 理解前提条件与字段语义。
- 按 HTTP 方法 + 路径更新，保留备注和标签；导入其他文档时保留已有接口。
- 保存计划时将每一步引用的接口复制为快照；API 后续同步不会更改已存计划行为。编辑计划时新增步骤或更换调用接口会获取当前 API 定义，其余步骤保留各自快照。
- OpenAPI 不包含的方法内部隐式字段，仍需在文档或业务备注中补充。扫描器会保留已有文档中核验过的表单、响应及认证补充。
- 源码扫描会自动分析未声明具体类型的返回 `data`：沿控制器与可解析的业务方法返回值，识别构造器中实际写入 data 的参数、对象初始化和局部结果对象的 data 赋值，展开匿名对象、嵌套对象、DTO、列表及字典。不同分支的结构使用 `anyOf` 分别显示，推断结果仅写入对应接口响应，不改全局通用 Result，也不覆盖已声明具体类型的 data。说明标记 `[代码推断]`，`x-apipilot-source` 记录源码位置；只读源码，不执行目标方法或调用 AI。递归结构限制展开深度。
- 扫描同一次自动补充可确定的字段说明：直接读取源码 XML summary（无需项目生成 XML 文件），匿名对象字段和 DTO 属性没有注释时，从实际赋值表达式生成来源说明，包含变量初始化/解构来源、格式和默认值原文；`x-apipilot-description-source` 标记源码位置。DTO 属性赋值会收集项目及引用项目中的最多三种不同来源，可能包括其他调用处，不视为当前接口每次必经路径。没有注释或赋值证据的字段保留空白，不把字段名称猜测为业务契约。这些说明直接进入扫描导出的 OpenAPI 并导入工作台，不需要事后调用 AI。已有 AI 业务说明优先于代码赋值摘要，正式源码注释优先；需要时补充工具仍可细化赋值摘要。

  该推断是基于源码和类型符号的有限静态分析，不代表完整业务路径或实际运行响应；使用默认 C# 源码解析与当前输出目录引用，未完整重放目标项目的条件编译、Compile 排除项或自定义序列化配置。反射、动态 JSON、外部程序集内部实现、复杂别名/工厂/构造器链等可能无法确定，保留未知或标注部分推断；成功与异常分支可能返回空 data。需要重新通过 `apipilot_scan_current_openapi` 扫描源码才会更新，页面“同步项目文档”仍只重新加载文档文件。

### AI 执行计划

1. 在「环境配置」设置服务地址、默认请求头和变量。
2. 在「设置」填写 OpenAI-compatible HTTPS 基础地址（例如 `https://api.example.com/v1`）、模型和 API key。
3. 在「AI 计划」选择环境和相关接口，可粘贴测例或填写本机测例文件路径，业务目标可选，然后按场景生成多条计划。
4. 在左侧分别打开生成的计划，检查步骤、源码依据、输入和断言；每条计划可独立点击「保存并执行」。

也可完全手工创建计划，或通过 MCP 让外部 AI 编排，无需配置内置模型密钥。

AI 生成的计划可直接手动修改：在「AI 计划」左侧选择计划，编辑名称、分类、说明、环境和场景参数；展开步骤可更换调用接口、修改请求 JSON、响应提取和断言，也能添加、移除或上下移动步骤。更换接口保留已有输入、提取和断言，需按新接口检查；如果计划带覆盖清单，增删步骤、更换接口或调整场景后需同步编辑「覆盖清单 JSON」，保存时会检查其对应关系。点击编辑器顶部或底部的「保存计划」即可持久保存，保存不会发送接口请求；「校验」检查执行条件，「保存并执行」才会在确认后实际调用接口。

默认基于绑定项目源码，组织为 **项目 → 测试大分类 → 具体场景计划 → 接口步骤及断言**。先分析主要业务、接口依赖、状态流转和关键风险，再确定适用的大分类、生成多条独立的冒烟计划。页面左侧按分类分组，可折叠和按分类/场景搜索；每条计划可单独查看、编辑和执行。

生成时参考九个分析方向：核心业务闭环、参数校验与边界、业务规则与状态流转、身份/权限/数据隔离、数据正确性与一致性、接口协作与异步处理、重复操作与并发控制、外部依赖与故障处理、资源生命周期与清理。这些是分析视角，不是必填目录；分类名称和数量由项目代码决定，可以合并、细化或采用项目业务名称，不按固定数量凑计划。没有异步任务就无需生成异步分类，有文件和后台任务则重点检查资源生命周期与任务结果。异常按实际规则和处理机制归类，避免堆进笼统的“异常测试”。冒烟每类选择关键代表用例，保持完整业务链路，不穷举参数组合、不做压力测试。

`category` 是 1–60 字的自由分类名，同类计划使用相同名称；页面可以直接修改并建议当前项目已有分类。旧计划的原分类继续显示，空分类归入“未分类”。每条生成计划只含一个具体 `scenario`，其步骤保留数据准备、业务调用、断言和清理，不依赖其他计划提取的变量。批次顶层 `coverage` 列出 `apiId/category/scenario/evidence/reason`，表示设计覆盖，不表示已执行通过。参数不足的业务场景必须保留完整步骤；`scenario` 留空仅用于用户明确排除范围或容量不足等真正未设计项；业务预期未知时保留人工确认步骤及待补预期参数。不为不存在的功能制造“不适用”清单，不创建空计划。

整批保存检查所选接口均有设计覆盖项或未设计原因、每个接口步骤有断言、分类和场景与覆盖清单对应；不要求每个接口分组交代固定类别。真正未设计内容保留在首条计划的覆盖清单中，便于刷新后继续检查。覆盖证据检查是否填写及结构对应，语义真实性和关键风险是否遗漏仍需人工核验，静态检索不保证穷尽代码分支。一次最多 50 条计划、合计 500 步、每条最多 100 步；所有计划校验通过才整批保存，任一失败不留下部分结果。

页面将「当前计划的设计覆盖」与折叠的「本批未设计项」分开展示，并显示步骤数及两类记录数。未设计项仅有风险依据和原因，没有执行步骤，不计作已覆盖或已执行；批次保存时附在首条计划供查阅。其他已生成场景在左侧各自的计划中查看；待补参数或人工环节应保留在对应计划步骤中。

权限规则待确认、缺少跨账号数据、故障模拟或并发能力时，仍需生成独立测试计划：用人工步骤保留规则确认、数据准备、故障设置、结果核查及恢复清理，已知接口照常编排；未知预期使用待补参数引用，不能猜测拒绝码或把当前程序行为当成正确业务规则。这些条件阻塞执行，不应只留在未设计清单中。

**设计完整性与执行就绪状态分开**。缺少测试账号、token、模型文件URL、转换类型、模型ID等值，不得删除正常流程或替换成缺参负例。计划声明 `parameters:[{name,description,value:null}]`，在实际请求位置引用 `{{name}}`，用户可在“场景参数”编辑 JSON 后保存；参数说明包含类型、合法范围、来源及准备要求。完整 JSON 占位符会保留已填写值的数字、布尔、对象等类型，断言 `expected` 也支持变量。已有接口可提供的数据仍应通过本计划前序步骤 `extract` 获取，不用手填参数取代创建和数据传递逻辑。计划参数值在运行变量报告中统一遮盖。

保存检查接口、schema、变量声明和场景结构，允许已声明参数暂为 null；没有声明的拼写错误变量仍拒绝保存。填写后的请求体参数类型仍需合法。校验/执行额外一次汇总所有未填写或空白参数及人工环节，未就绪时在任何业务请求之前阻止整条计划。页面“保存并执行”先保存完整设计，再检查是否就绪。

必要的上传、异步等待、下载验证、故障注入等若缺少接口或执行器能力，按正确顺序保留为 `kind:"manual"` 步骤，`apiId:""`，`instructions` 写清操作、输入输出、等待/验收条件和代码依据；相关输出可声明待补参数。其余已有接口保留 `kind:"api"` 的请求、提取和断言。有 manual 时计划可保存，但自动执行整条阻止，绝不静默跳过或冒称已完成；需后续实现或明确衔接这些环节后才能执行。当前不会实际执行人工步骤或提供自动轮询能力。

显式提供测例文本或文件时以测例为准；留空默认直接读取源码。取消页面“直接基于源码设计”或传 `preferSourceCode:false`（MCP 为 `prefer_source_code:false`）可恢复自动发现项目测例，找不到测例再读源码。未绑定源码且未提供测例时会报错。源码检索包括 Web 项目及直接/间接项目引用，扩展读取调用方法的相关实现，保留较宽的分支上下文；合计最多约 160 KB、单文件约 24 KB，可能截断或遗漏，不等于完整调用图。

测例支持 UTF-8 的 `.txt/.md/.json/.csv/.tsv/.feature/.http/.cs` 文件；相对路径基于绑定源码目录，最多 30 个文件、合计 100 KB。自动发现范围是绑定源码目录内部（绑定 csproj 时为其所在目录），包括 `tests/testcases/测例/测试用例` 文件夹，或名称包含 `testcase/测例/测试用例`、以 `Test/Tests/.test` 结尾的文件，以及 `.feature` 文件；跳过 bin/obj 等产物。Excel、Word、PDF 测例需先转为文本，指定文件读取失败直接报错。

缺参或请求体类型非法的负例可显式设置 `allowInvalidInput:true`，同时必须有确定的 HTTP 错误码或业务失败值断言；仍检查接口、环境、变量、断言及路径参数。预期非 2xx 须用 `httpStatus/equals` 指定确切状态码，其余业务断言也必须通过。普通步骤继续检查必填参数及 JSON schema。环境公共认证头会自动发送，省略步骤认证头不等于未认证。缺少账号、测试文件、数据准备能力或依赖故障注入的场景应列为未覆盖。

MCP 调用 `apipilot_generate_plan` 默认使用当前智能体，无需配置工作台 AI 密钥。工具先返回测例或源码、接口和环境上下文（`completed:false`），智能体据此按场景生成多条计划，再调用 `apipilot_create_plans`，传入返回的 `projectId`、`revision`、`selectedApiIds`（分别对应 `project_id`、`revision`、`api_ids`），以及 `environment_id`、`plans`、整批 `coverage`。保存时校验项目数据是否变化，返回上下文不代表计划已保存。按已有测例生成：

```json
{
  "environment_id": "local",
  "goal": "按查询测例编排并校验预期结果",
  "test_case_files": ["testcases/query.md"]
}
```

省略 `test_case_files` 和 `test_cases` 默认直接基于源码生成冒烟测试集；可用 `api_ids` 限定接口范围。仅显式传入 `use_configured_ai:true` 时，工作台调用其配置的 AI 服务，要求输出 `{plans:[...],coverage:[...]}`，整批校验并分别保存计划。HTTP `ai/generate-plan` 和这条 MCP 路径返回 `{projectId,plans,coverage}`，不再返回单个计划对象。`apipilot_create_plan` 也可用于保存外部 AI 或人工已经编好的步骤。

输入支持 `query`、`path`、`headers`、`cookies`、`body`、`auth`。用 `{{变量名}}` 引用环境或前序步骤提取的值。示例：

```json
{
  "input": {"headers": {"loginToken": "{{loginToken}}"}},
  "extract": [{"name": "resourceId", "jsonPath": "$.data.items[0].id"}],
  "assertions": [{"kind": "jsonPath", "path": "$.status.code", "operator": "equals", "expected": 1, "message": "业务成功"}]
}
```

支持 JSON 点路径及数组索引，断言类型有 `httpStatus`、`jsonPath`、`contains`；操作符有 `equals`、`notEquals`、`exists`、`contains`、`greaterThan`。新生成的计划每条只包含一个具体场景，计划内顺序执行，失败后跳过后续依赖步骤，其他计划可通过测试集批量执行；各计划提取变量隔离，环境变量共用。已保存的多场景旧计划仍支持场景内失败、继续其他场景。没有 `scenario` 的旧计划保持失败即停止。测试数据在远端的状态不会自动隔离，场景必须自行准备；显式标记 alwaysRun=true 的清理步骤在场景失败后仍尝试执行，缺少前序输出会如实失败；用户取消后不继续发清理请求。运行报告显示响应、耗时、断言和提取变量，可导出 JSON、HTML 或 Excel，并对比历史运行。

### MCP

在「MCP」点击「启用并生成配置」，选择 Codex / Claude Desktop / Cursor 格式并复制。配置使用独立 exe 的 `--mcp-stdio` 桥接，工作台 HTTP 服务需保持运行。连接不需要访问密钥；任何本机进程都能访问已启用的 MCP，包括执行已保存的计划。

提供以下工具：

| 工具 | 用途 |
|---|---|
| `apipilot_scan_current_openapi` | 从指定源码目录或当前绑定的源码项目扫描接口 |
| `apipilot_get_description_context` | 获取单个接口缺失说明和相关源码，供智能体生成 |
| `apipilot_save_descriptions` | 保存智能体生成且有源码证据的说明 |
| `apipilot_complete_descriptions` | 默认启动客户端 AI 的全项目说明补充工作流，无需独立 AI 配置；可选显式调用工作台 AI |
| `apipilot_list_apis` | 搜索接口 |
| `apipilot_get_api_detail` | 读取接口定义 |
| `apipilot_list_environments` | 读取环境名称及变量名 |
| `apipilot_list_plans` | 列出计划 |
| `apipilot_get_plan` | 读取计划 |
| `apipilot_create_plan` | 兼容手工或已编排的单条计划 |
| `apipilot_create_plans` | 按场景整批校验、分别保存到指定项目；不执行 |
| `apipilot_generate_plan` | 默认返回项目源码上下文供智能体生成多条场景计划；可显式使用工作台 AI 整批生成并保存 |
| `apipilot_validate_plan` | 再次校验计划 |
| `apipilot_execute_plan` | 显式执行已保存计划 |
| `apipilot_get_run_result` | 查询脱敏报告 |

## 本地数据与边界

- 默认数据：`%LOCALAPPDATA%\FarmPaperlessSercvice\ApiPilot`。`APIPILOT_DATA_DIR` 可覆盖目录。
- 工作区使用 Data Protection 加密，Windows 上再用当前用户 DPAPI 保护加密密钥。
- 仅监听 loopback；拒绝外部 Origin；启用后的 MCP 不验证令牌，本机进程均可调用。
- 本工具不会改变 APIPost 或业务服务的 License。实际请求业务接口时，原服务自己的登录、权限与许可校验仍有效。
- AI 生成时会向配置的模型服务发送所选接口文档、业务备注、需求，以及测例或相关源码片段；不主动读取或发送环境变量值，测例及源码本身包含的内容由调用方确认。
- 当前支持场景分组内的顺序步骤、测试集顺序执行、JSON/文本/URL编码表单、multipart 文件、有界 GET 轮询和下载元数据校验；不支持任意循环、条件分支、并行步骤及完整 JSON Schema 标准校验。文件由页面选择并保存为 base64，不读取计划中任意磁盘路径。兼容保存 `preScript`/`postScript` 字段，但不会执行任意 JavaScript；MCP 创建计划拒绝脚本字段，跨步骤数据应使用确定性的 `Extract` 和 `{{变量}}`。
- 创建项目时可填写源码根目录、项目目录或 `.csproj` 文件；MCP 扫描可直接传入 `source_path`，会构建源码并按 Web 项目分别更新接口库。扫描器不启动业务程序或调用 AI；自定义构建步骤的行为由目标项目决定。
- 顶部「管理项目」可选择任意项目，编辑名称和源码绑定（留空解除绑定），已有接口、环境、计划和执行记录保留；修改绑定后通过页面「同步项目文档」或 MCP 重新扫描以更新接口。删除需再次确认，会移除该项目在工作台内的全部数据，不删除磁盘源码，且至少保留一个项目；删除当前项目后自动切换到剩余项目。删除不会中断已经开始的请求，其运行结果不会写入其他项目。
- 导入按方法和路径合并，schema 按名称合并；不同系统出现相同路由或同名模型时，应使用独立数据目录。

## 发布与验证

```powershell
dotnet publish .\ApiPilotHost.csproj -c Release -o .\publish
dotnet run --project .\tests\AiContract\AiContract.csproj
# 浏览器测试需要 Playwright；PLAYWRIGHT_PATH 可指定已安装模块的绝对路径。
node .\tests\integration.cjs
node .\tests\features.cjs
# 扫描回归会构建临时多项目 fixture，不启动业务服务。
python .\tests\scan-regression.py
```

发布目录的 `ApiPilotHost.exe` 可单独启动，需 ASP.NET Core 10 runtime。从发布目录启动后访问上面的本机地址。

APIPost 逻辑调查记录位于 [docs/api/apipost-ai-flow-mcp-analysis.md](../docs/api/apipost-ai-flow-mcp-analysis.md)。本实现参考其 MCP 项目授权、独立流程步骤快照、串行执行和运行摘要/详情分离模型；APIPost JavaScript 前后置脚本属于对方代码执行能力，目前不在执行器范围内。

已验证：接口导入/保留备注、schema 引用与变量校验、保存后快照隔离、顺序执行、数组提取、断言、失败停止、敏感字段遮盖、MCP 本机连接/只读工具/文档同步/stdio，以及五个界面与环境弹窗。AI 通过替身 HTTP handler 验证请求地址、密钥隔离、计划保存及拒绝虚构接口。**未调用真实模型提供商，也未发送真实业务请求。**


## 工作台增强功能

- **测试集**：左侧「测试集」勾选已保存计划，保存为冒烟或回归集合。执行前检查全部计划，任何计划缺参数或包含人工环节则整批不发送请求；就绪后按保存的顺序执行，失败计划不阻止其他独立计划。每条计划保留自己的环境和变量。编辑器可将安全的清理操作标记为 `alwaysRun:true`，取消不触发额外清理请求。
- **参数表单**：声明 `parameters:[{name,description,type,value,choices}]`，`type` 支持 auto/string/integer/number/boolean/object/array/file。自动模式优先使用已有值类型或绑定接口参数的 Schema；无法确定时按字符串显示，可手动改类型。`choices` 可选，用于下拉框。null 表示待补，数字和布尔保持原生类型；高级 JSON 编辑仍保留。
- **项目总览**：区分已设计接口与最近有效运行中实际通过的接口，列出待补参数、人工步骤及就绪错误，点击进入计划或报告。计划修改后的旧运行不计入当前验证，受扫描影响、待复查的计划也不计入。统计只涵盖本机保留的记录，不宣称穷尽业务分支。
- **扫描去重与预览**：用规范化 Web `.csproj` 绝对路径匹配项目；根目录、Web目录与 `.csproj` 扫描共用匹配。新建相同绑定会复用已有项目，编辑到其他项目的绑定会拒绝。已有重复项目不自动合并或删除。页面扫描先预览新增/修改/移除及受影响计划，应用后移除失效接口但保留计划快照，相关计划须复查、采用最新定义后才能执行。预览保留15分钟；预览后接口、模型或计划变更则拒绝应用。MCP 扫描默认保留直接更新行为，传 `preview_only:true` 则只返回预览，再调用 `apipilot_apply_scan`。源码扫描仍是静态发现，动态注册和外部控制器可能遗漏；返回 `failures` 必须逐项检查。
- **异步与文件**：GET api 步骤可设置 `poll:{path,equals,failureValues,intervalMs,timeoutMs,maxAttempts}`，最多300秒/300次、间隔100–60000ms，终态仍检查全部断言。失败状态基于项目契约填写。文件参数由用户选择，表示为 `{fileName,contentType,base64}`，仅支持 multipart，单文件最多1MB；整个 HTTP 计划最多8MB，MCP 单消息最多2MB。GET `kind:"download"` 读取最多2MB，响应转为 `{size,sha256,contentType,fileName}`，用普通 JSONPath 断言验证；不将下载正文保存到任意本地路径。
- **报告对比**：「执行记录」可下载 JSON/HTML/真实 `.xlsx`，对比两次脱敏响应、HTTP/断言结果及步骤耗时。差异最多展示1000条；Excel 单元格按标准限制为32767字符，完整保留的结果见 JSON。不同计划可比较，但需自行判断可比性。
- **实时执行与停止**：页面执行返回后台任务ID，每600ms读取状态、当前步骤与结果；断开页面不停止后台执行。显式停止会取消当前请求/等待及后续步骤，已发生的远端写入不会回滚。最多4个后台任务同时运行；每个任务固定开始时的项目快照。任务摘要持久保存，服务重启将未完成任务标为中断，不自动重放。设置页可重新打开任务进度。同步 `/plans/{id}/execute` 和旧 MCP `apipilot_execute_plan` 保留兼容行为。
- **备份迁移**：「设置」导出当前项目 JSON，默认清除环境请求头/变量值、计划参数值、认证字段与运行记录，源码绑定也清除；任意正文/备注中的自定义敏感内容仍需检查。可显式勾选包含凭据导出明文备份。导入先选择新建或合并、预览数量和冲突，再确认；合并保留已有同ID内容，不覆盖现有凭据。导入不恢复运行历史和后台任务、不执行计划，源码路径需重新绑定。HTTP 备份最多8MB，预览15分钟有效；目标变化后需重做预览。

新增 MCP 工具：`apipilot_get_overview`、`apipilot_list_suites`、`apipilot_save_suite`、`apipilot_validate_suite`、`apipilot_start_execution`、`apipilot_get_execution`、`apipilot_stop_execution`、`apipilot_apply_scan`、`apipilot_review_plan`、`apipilot_compare_runs`、`apipilot_export_project`、`apipilot_preview_import`、`apipilot_apply_import`。读取、保存与预览不调用业务请求；必须明确调用执行工具才运行。默认生成仍使用调用智能体，不要求另配AI服务。

增强回归：先 `dotnet build ApiPilotHost.csproj --no-restore -o test-output/features-build`，将 `APIPILOT_HOST_DLL` 指向该目录的 DLL；设置 `PLAYWRIGHT_PATH` 为已有 Playwright 模块，再运行上述 integration/features/scan-regression。`tests/features.cjs` 使用动态端口和独立数据目录，`test-output/features-result.json` 保存验证摘要。没有真实业务请求或真实模型调用。
