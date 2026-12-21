# TestPilot MCP 详细使用文档

适用项目：本仓库的 TestPilot 本地 API 集成测试工作台。  
最近更新于 2026 年 12 月 21 日。
核对依据：当前工作区源码中的 MCP 工具定义、扫描、说明补充、计划保存和执行逻辑。实际运行服务可能尚未更新；连接后以该服务返回的 `tools/list` 为准。

本文中的“智能体”指连接 MCP 的 AI 客户端；“工作台”指 TestPilot；“业务服务”指实际被测试的 API 服务。

## 目录

1. [用途与职责](#1-用途与职责)
2. [启动工作台与配置环境](#2-启动工作台与配置环境)
3. [连接 AI 客户端](#3-连接-ai-客户端)
4. [推荐使用流程](#4-推荐使用流程)
5. [九个 MCP 工具总览](#5-九个-mcp-工具总览)
6. [扫描与更新接口](#6-扫描与更新接口)
7. [查询接口与补充说明](#7-查询接口与补充说明)
8. [获取计划设计上下文](#8-获取计划设计上下文)
9. [保存计划与生成记录](#9-保存计划与生成记录)
10. [计划、参数和步骤结构](#10-计划参数和步骤结构)
11. [完整计划保存示例](#11-完整计划保存示例)
12. [校验、执行、查询与停止](#12-校验执行查询与停止)
13. [认证、文件、轮询与下载](#13-认证文件轮询与下载)
14. [修改已有计划与处理接口变更](#14-修改已有计划与处理接口变更)
15. [可复制的智能体任务指令](#15-可复制的智能体任务指令)
16. [协议调试与返回结果](#16-协议调试与返回结果)
17. [限制与常见问题](#17-限制与常见问题)
18. [源码与其他文档](#18-源码与其他文档)

## 1. 用途与职责

TestPilot 通过 MCP 向智能体提供接口扫描、接口查询、说明补充、测试计划维护和执行能力。智能体使用自身模型阅读资料和设计测试，不需要再为工作台配置另一套 AI 服务地址、模型或 API Key。

| 参与方 | 主要职责 |
|---|---|
| 用户 | 提供源码位置、测试目标和业务依据；配置执行环境；补充真实输入；决定是否执行 |
| 智能体 | 阅读源码、需求和用例；调用 MCP 查询和保存；设计接口步骤、变量提取及断言；分析结果 |
| TestPilot | 保存接口及计划；检查执行条件；发送 HTTP 请求；记录进度和报告 |
| 业务服务 | 提供真实接口，执行自身认证、业务规则和数据写入 |

### 1.1 测试范围

本工具生成和维护通过公开 HTTP 接口执行的集成测试，适用于业务流程、状态流转、跨接口数据传递，以及接口与认证、数据库、文件、对象存储、队列或外部服务的交互。

单个接口也可以构成集成测试，判断依据是测试的行为和边界。纯函数、内部方法、mock 隔离逻辑和简单字段校验的穷举不单独生成计划。有业务依据的权限、HTTP 绑定或序列化契约、非法操作后持久数据不变等代表性负例可以保留。

已有用例混有单元测试时，在生成摘要中记录原编号、出处和排除理由；这些排除项不算集成覆盖，也不作为待补集成测试缺口。历史计划不会自动删除。

### 1.2 区分四种结果

| 结果 | 表示什么 |
|---|---|
| 已获取上下文 | 智能体获得了设计资料，还没有因此创建计划 |
| 已保存计划 | 计划结构和存储校验通过，可能还有参数或业务规则待补 |
| 就绪检查通过 | 当前保存内容满足运行前检查，尚未证明业务执行成功 |
| 实际执行通过 | 本次运行的请求和断言通过；结论限于计划实际验证的内容 |

获取上下文、保存、校验都不会发送被测业务请求。执行由 `testpilot_execute_plan` 单独触发。

## 2. 启动工作台与配置环境

### 2.1 启动

安装 .NET 10 SDK 后，在 Visual Studio 打开 `TestPilot.slnx`，选择 `TestPilot.Api` 为启动项目，按 **F5**。无需额外运行脚本。

也可以通过命令行启动。

```powershell
Set-Location 'F:\AI\ApiPilotHost'
dotnet run --project TestPilot.Api/TestPilot.Api.csproj
```

默认打开：`http://127.0.0.1:17881`。

指定其他端口：

```powershell
dotnet run --project TestPilot.Api/TestPilot.Api.csproj -- --Port 17883
```

同一端口只启动一个主服务。使用 MCP 时保持主服务运行，`--mcp-stdio` 桥接程序仅转发请求，不会启动主服务或占用监听端口。

### 2.2 录入新项目或选择已有项目

第一次录入时，准备好 TestPilot 服务所在电脑能访问的源码目录，按第 3 节连接智能体，再按第 4 节扫描导入。工作台会按源码路径创建或更新项目。只想导入一个服务时，可以直接给出它的 `.csproj` 文件路径。

已有项目可以在网页顶部选择，在「项目设置」中查看项目名称和源码位置。网页的项目选择只对当前标签页生效。在新的智能体对话中，请说明项目名称，重名时补充源码路径。

服务端升级后，请重新加载工具列表。共享账号和密钥允许访问全部项目。

### 2.3 准备运行测试时再配置执行环境

在「项目设置 → 执行环境」中填写测试服务信息，点击「保存环境」。只录入接口时可以跳过这一步。

| 配置 | 示例及说明 |
|---|---|
| 名称 | 例如「订单测试环境」，告诉智能体用哪个环境时直接说名称 |
| 服务地址 | 例如 `http://localhost:8001`，应对应真实被测服务 |
| 公共 token 或角色 token | 共用账号时可填公共 token。需要区分管理员、普通用户等身份时，按角色填写 |
| 其他公共请求头 | 例如租户、语言等业务约定的请求头 |
| 环境变量 | 各计划可用 `{{变量名}}` 引用的值 |

`17881` 是工作台默认端口，不能据此推断业务服务地址。新建环境中的 `http://localhost:8001` 只是默认值，需核对。

请求使用接口库中的路径和执行环境的 origin 组装。当前路径处理会从 `/` 开始，不应依赖基础地址中的子路径自动充当所有接口的前缀。

## 3. 连接 AI 客户端

### 3.1 推荐方式：复制工作台生成的配置

1. 启动工作台，打开「MCP 连接」页面。
2. 登录并点击“启用并生成配置”。服务已经启用时点击“生成配置”。
3. 通过服务器内网 IP 登录时，直接复制局域网配置。通过回环地址登录时，按客户端位置选择本机或局域网配置。
4. 将配置加入客户端的 MCP 设置，重新连接或重启客户端。
5. 检查工具列表是否包含本文列出的 9 个 `testpilot_` 工具。

Codex 和 Cursor 可直接连接服务器，无需在客户端安装 TestPilot。局域网 Claude Desktop 配置使用 stdio，需要把新版桥接程序及依赖放到客户端，并将 `command` 改为客户端的程序路径。下文 3.3 和 3.4 展示本机桥接示例。

### 3.2 连接结构

```text
AI 客户端
  → 通过 HTTP 直连，或启动 TestPilot.Api --mcp-stdio 转发 JSON-RPC 消息
  → 工作台 /api/testpilot/mcp
  → 工作台查询、保存或执行
  → 仅执行时向所选环境的业务服务发送请求
```

主服务和桥接进程承担不同职责。关闭主服务后，桥接进程无法继续提供工具调用。

### 3.3 JSON 配置示例

以下展示工作台生成配置的结构。将 DLL 路径替换为实际运行版本；可以直接使用页面生成的 JSON。

```json
{
  "mcpServers": {
    "testpilot": {
      "command": "dotnet",
      "args": [
        "F:\\AI\\ApiPilotHost\\bin\\runtime\\实际运行目录\\TestPilot.Api.dll",
        "--mcp-stdio"
      ],
      "env": {
        "TESTPILOT_MCP_URL": "http://127.0.0.1:17881/api/testpilot/mcp"
      }
    }
  }
}
```

若主程序以 `.exe` 运行，页面可能生成以该 `.exe` 为 `command`、仅传入 `--mcp-stdio` 的配置。这与通过 `dotnet` 启动 DLL 的形式都由源码支持。

### 3.4 TOML 配置示例

以下为工作台生成的 TOML 结构，实际内容以页面为准：

```toml
[mcp_servers.testpilot]
command = "dotnet"
args = ["F:\\AI\\ApiPilotHost\\bin\\runtime\\实际运行目录\\TestPilot.Api.dll", "--mcp-stdio"]

[mcp_servers.testpilot.env]
TESTPILOT_MCP_URL = "http://127.0.0.1:17881/api/testpilot/mcp"
```

### 3.5 服务器部署与认证

服务端将 `ListenAddress` 设为内网 IP 或 `0.0.0.0`。仅监听回环时无法从其他电脑连接。无桌面服务器可在启动前通过 `TESTPILOT_ACCESS_PASSWORD` 配置管理员登录密码。用服务器内网 IP 和实际端口登录，工作台按本次访问的网卡生成地址。源码目录和执行环境中的 `localhost` 都由服务器解析。

- 本机进程通过回环或自身网卡 IP 调用已启用的 MCP 时无需密钥。
- 其他电脑使用工作台自动生成的配置。HTTP 客户端通过 `Authorization: Bearer <密钥>` 认证，stdio 桥接使用 `TESTPILOT_MCP_URL` 和 `TESTPILOT_MCP_TOKEN`。工作台登录会话和被测业务凭据各自独立。
- 共享密钥允许调用全部工具。请只在可信内网使用，HTTP 明文传输，不要把生成的配置放进共享仓库。重启和再次生成配置会沿用密钥，关闭 MCP 后再启用会生成新密钥。工作台登录密码变化不会使已发出的密钥失效。
- 服务端支持无状态 JSON-RPC POST，通知成功时返回 HTTP 202，不提供 GET 事件流。

## 4. 推荐使用流程

### 4.1 第一次录入项目

打开「MCP 连接 → 新项目录入」。在同一段智能体对话中依次发送以下两条消息。把示例路径换成你的源码路径即可，无需提前建项目或查找编号。

> 请用 TestPilot 扫描 D:\Work\OrderApi，列出找到的 Web 项目、接口变更和扫描失败的原因。先预览，暂不导入。

检查预览中的项目范围。导入时会一起处理所有扫描成功的项目。如果只需要其中一个，请用它的 `.csproj` 文件路径重新扫描。范围正确后再发送第二条。

> 请导入刚才预览中的所有成功项目，按源码补齐请求参数和返回字段的说明。告诉我每个项目导入了多少接口，还有哪些字段缺少依据。

刷新工作台，在顶部选择新项目，打开「API 接口」查看结果。**只录入接口，到这里就完成了。**

### 4.2 继续做集成测试

1. 在「项目设置 → 执行环境」填写服务地址，按需配置公共或角色 token，点击「保存环境」。
2. 把业务目标、需求或已有用例发给智能体。查看计划预览，核对预期结果、数据来源、写入和清理范围后再保存。
3. 在「总览 → 测试有效性审查」查看建议，在「AI 计划 → 集中准备输入」补齐参数和文件。请智能体校验计划，核对环境、地址和要跑的数据组后再明确要求执行。
4. 在「执行记录」查看结果。「MCP 连接 → 常用任务」提供批量执行、对比历史和分析代码改动等示例。「工具参考」按工具列出详细参数示例。这两个页签复制指令时会带上网页当前选择的项目。

只生成计划时，一句话即可：

> 根据这个项目的需求和源码生成订单取消的集成自测计划，覆盖主流程、状态限制和权限，真实输入留待补充，通过 MCP 保存并校验，先不要执行。

用户无需逐个编写接口步骤。接口选择、调用顺序、变量关联和断言由智能体根据资料推导。

## 5. 九个 MCP 工具总览

| 工具 | 功能 | 对工作台的影响 | 是否发业务请求 |
|---|---|---|---|
| `testpilot_list_projects` | 查询项目 ID、名称、源码路径和数量 | 只读 | 否 |
| `testpilot_scan_apis` | 源码扫描预览及应用 | preview 暂存预览；apply 更新接口库及相关标记 | 否，但扫描会构建目标项目 |
| `testpilot_get_apis` | 搜索接口、读取详情 | 只读 | 否 |
| `testpilot_complete_descriptions` | 从源码展开响应结构、获取补说明上下文及保存说明 | context 可更新响应目录及计划待复核标记；save 写入说明 | 否 |
| `testpilot_get_plan_context` | 读取计划、环境、生成记录及源码上下文 | 只读 | 否 |
| `testpilot_save_plans` | 预览、创建或更新计划，保存生成记录，追加断言或补测组 | 预览不写入，保存时原子写入 | 否 |
| `testpilot_validate_plan` | 检查已保存计划是否就绪 | 返回检查结果 | 否 |
| `testpilot_execute_plan` | 启动单条计划的后台执行 | 创建任务及运行结果 | 是 |
| `testpilot_execution` | 查询任务、报告对比、诊断、有效性审查、变更影响、测试点、资源与补测线索、停止任务 | record_diagnosis 写入结论，stop 请求取消，其余只读 | 否 |

旧版 `apipilot_*` 名称不属于当前工具集合。客户端仍显示旧工具时，应核对运行版本并重新连接刷新定义。

下文 JSON 除第 16 节外均为工具的 `arguments` 对象，不是完整 JSON-RPC 请求。字段名需保持原样：工具参数常用 `snake_case`，计划内部和返回值通常使用 `camelCase`。

## 6. 扫描与更新接口

工具：`testpilot_scan_apis`。

| 参数 | 类型 | 必填条件 | 说明 |
|---|---|---|---|
| `action` | string | 必填 | `preview` 或 `apply` |
| `project_id` | string | 预览已有绑定时提供 | 绑定必须唯一指向一个 Web 项目。应用时如提供，需与预览目标一致 |
| `source_path` | string | 未提供项目 ID 时预览必填 | 源码目录或 Web `.csproj`。同时指定项目 ID 时必须匹配已有绑定 |
| `preview_id` | string | apply 必填 | 先前预览返回的 `previewId` |

### 6.1 获取扫描预览

```json
{
  "action": "preview",
  "source_path": "D:\\Projects\\OrderService"
}
```

关键返回内容：

| 字段 | 含义 |
|---|---|
| `previewId` | 后续应用使用的标识 |
| `expiresInSeconds` | 当前为 900 秒 |
| `projects[]` | 成功扫描的项目，包含文件、项目 ID 和变更 |
| `projects[].changes.added` | 新增接口 ID |
| `projects[].changes.changed` | 契约变化的接口 ID |
| `projects[].changes.removed` | 本次扫描不再存在的接口 ID |
| `projects[].changes.affectedPlans` | 受契约变更或移除影响的计划 ID |
| `failures[]` | 失败的项目及错误信息 |

根目录下有多个 Web 项目时会逐个尝试，不能仅看调用没有报错就认定全部成功。应同时检查 `projects` 和 `failures`。

### 6.2 应用已核对的预览

```json
{
  "action": "apply",
  "preview_id": "替换为返回的previewId"
}
```

应用成功后，核对 `projects[].projectId`、`operations`、变更清单及 `failures`。已应用预览会被移除；过期、服务重启或预览期间项目数据变化后，需要重新预览。

应用会移除目录中本次已消失的接口，并将受影响的计划标记为需要复查；已有计划的接口快照会保留。应用不会切换任何页面的项目。

扫描会调用目标项目的 `dotnet build --no-restore`，可能运行其自定义构建步骤；它不执行测试计划。构建失败时先检查 SDK、还原结果、项目引用和构建错误。静态扫描不保证覆盖所有 Minimal API、动态注册或外部控制器。

## 7. 查询接口与补充说明

### 7.1 查询接口

工具：`testpilot_get_apis`。

| 参数 | 类型 | 说明 |
|---|---|---|
| `project_id` | string | 必填，使用项目列表返回的 ID |
| `api_id` | string | 指定后读取单个接口详情，优先于搜索参数 |
| `keyword` | string | 按名称、路径、说明和备注搜索 |
| `group` | string | 按分组名称包含匹配 |
| `offset` | integer | 从 0 开始，默认 0 |
| `limit` | integer | 1–200，默认 100 |

```json
{
  "project_id": "替换为项目ID",
  "keyword": "订单",
  "offset": 0,
  "limit": 100
}
```

搜索返回 `total`、`offset`、`limit` 和 `apis`。当 `offset + apis.length < total` 时继续分页，避免遗漏接口。

读取详情：

```json
{
  "project_id": "替换为项目ID",
  "api_id": "GET:/api/orders/{id}"
}
```

API ID 从实际接口列表复制。示例中的路由不代表当前项目一定存在。设计请求前，应核对接口参数、请求媒体类型、请求 schema、响应定义和认证约定。

### 7.2 补充接口、请求及响应说明

工具：`testpilot_complete_descriptions`。

`action=context` 会先调用绑定项目的源码扫描器，按接口展开 `data` 的实际对象、数组和分支，再生成缺失说明清单；无需额外调用扫描工具。源码未变化时复用扫描结果，引用项目源码变化后自动重新扫描。不启动目标业务服务，不调用业务接口，不增删接口。已有字段说明按兼容结构保留；响应结构变化会保留计划快照，并将受影响计划标为待复核。

返回的 `sourceSchema.status` 为 `ready`、`partial`、`failed`、`unavailable` 或 `not_needed`。`updatedApis` 是更新接口数，`expandedApis` 是展开接口数；`unresolvedApis` 列出结构仍不确定、仅部分推断或源码中未匹配的接口；`error` 提供失败原因。动态构造等缺少静态证据的结构不会编造。结构更新与说明保存分别计数，不能把 `updatedApis` 当作 `added`。

| 参数 | 类型 | 必填条件 | 说明 |
|---|---|---|---|
| `action` | string | 必填 | `context` 或 `save` |
| `project_id` | string | 必填 | context 和 save 使用同一个项目 ID |
| `api_id` | string | 单接口 context、save 必填 | 目标接口 ID |
| `revision` | string | save 必填 | 本接口刚读取到的说明上下文版本 |
| `items` | array | save 必填 | 最多 200 项，每项含 `id`、`description`、`evidence` |

先获取全项目任务清单：

```json
{
  "project_id": "替换为项目ID",
  "action": "context"
}
```

再逐接口读取：

```json
{
  "action": "context",
  "project_id": "替换为projectId",
  "api_id": "GET:/api/orders/{id}"
}
```

智能体阅读返回的 `input.targets` 和 `input.sources`，为有证据的缺失项撰写说明，再保存：

```json
{
  "action": "save",
  "project_id": "替换为projectId",
  "api_id": "GET:/api/orders/{id}",
  "revision": "替换为本接口说明上下文的revision",
  "items": [
    {
      "id": "替换为targets中的id",
      "description": "根据实际源码撰写的字段含义",
      "evidence": "替换为sources中连续出现且至少8字符的源码原文"
    }
  ]
}
```

说明长度为 1–500 字符。`id` 使用本次 targets 给出的标识；`evidence` 必须逐字来自本次 sources 的连续原文，不能改写成摘要。

检查范围包括接口说明、请求参数、请求体，以及各响应状态和媒体类型中的字段、嵌套对象、数组、字典、引用模型和组合分支。父对象有说明不代表子字段完成。

每个接口按“读取 → 分析 → 保存”顺序完成后，再处理下一个接口；共享模型保存会使其他旧上下文版本失效。没有证据的说明可能被跳过，应以返回的 `added`、`remaining` 和消息汇总成果。只取得任务清单不等于完成补充，源码原文校验也不自动证明业务解释正确。

## 8. 获取计划设计上下文

工具：`testpilot_get_plan_context`。

### 8.1 参数

| 参数 | 类型 | 用途 |
|---|---|---|
| `project_id` | string | 必填，使用项目列表返回的 ID |
| `plan_id` | string | 读取已有计划详情，继承其默认环境及生成记录关联 |
| `generation_id` | string | 读取指定生成记录、来源和缺口 |
| `generation_mode` | string | `auto`、`selfTest`、`testCases` |
| `environment_id` | string | 请求设计源码上下文时需有有效环境，可从已有计划继承 |
| `goal` | string | 简短业务目标；提供此字段会触发源码上下文读取 |
| `include_source` | boolean | 明确要求读取相关源码 |
| `api_ids` | string[] | 限定设计接口范围；空或省略通常使用当前接口库，读取已有计划时默认用其步骤接口 |
| `keyword` | string | 筛选返回的计划列表，按计划名称和说明匹配 |
| `reference_material` | string | 智能体已阅读的需求、设计等摘录，保留位置和版本 |
| `changes` | string | 本次变更范围及影响 |
| `test_cases` | string | 已有测试用例文本 |
| `test_case_files` | string[] | 工作台可读取的本机文本测例文件路径 |

只提供项目 ID 即可列出该项目的计划、环境和生成记录摘要。

```json
{ "project_id": "替换为项目ID" }
```

此调用不要求立即提供目标或读取源码，适合先确认环境 ID 和项目身份。

### 8.2 开发自测

没有正式测试用例时：

```json
{
  "project_id": "替换为项目ID",
  "generation_mode": "selfTest",
  "environment_id": "替换为有效环境ID",
  "goal": "对订单取消功能做集成自测，覆盖主流程、状态限制和权限",
  "reference_material": "需求文档v2：仅待支付订单允许由订单所有者取消。实际使用时填写真实出处及摘录。",
  "changes": "本次调整取消状态判断和所有者权限检查",
  "include_source": true
}
```

优先根据需求、设计和明确契约确定预期。只有源码时，将依据标记为当前实现，说明能够验证的流程与一致性范围，不将当前实现当作业务规则正确的证明。

### 8.3 已有用例自动化

```json
{
  "project_id": "替换为项目ID",
  "generation_mode": "testCases",
  "environment_id": "替换为有效环境ID",
  "goal": "将订单取消用例转换为接口集成计划，先保存不要执行",
  "test_cases": "示例格式：TC-ORDER-001，v2。前置：本人待支付订单。操作：取消后查询。预期：状态变为已取消。实际使用时提供真实原文。"
}
```

`testCases` 模式必须提供非空 `test_cases` 或文件列表。`auto` 按本次是否提供用例选择模式：有则为 `testCases`，否则为 `selfTest`；未显式指定模式且读取已有生成记录时，也可能沿用其模式。

文本文件示例：

```json
{
  "project_id": "替换为项目ID",
  "generation_mode": "testCases",
  "environment_id": "替换为有效环境ID",
  "test_case_files": [
    "D:\\Projects\\OrderService\\tests\\cases\\cancel.md"
  ]
}
```

支持 `.txt`、`.md`、`.json`、`.csv`、`.tsv`、`.feature`、`.cs`、`.http`；文件需为有效 UTF-8 文本。相对路径相对于绑定源码目录；绑定 `.csproj` 时相对于该文件所在目录。工作台最多读取 30 个文件，用例文本合计不超过 100,000 字节。

Word、PDF、Excel 和外部平台内容由智能体通过自身能力读取，然后传入带原编号、出处和版本的摘录，工作台不直接解析这些格式。

### 8.4 如何处理返回内容

关键返回字段包括 `projectId`、`revision`、`environmentId`、`plans`、`plan`、`generations`、`generation`、`environments`、`definitions`、`context` 和 `instruction`。

`mode: "client_ai"`、`completed: false` 表示下一步由当前智能体设计并调用保存工具，不表示需要再配置 AI 服务，也不表示已经生成计划。

环境列表返回地址、变量名和请求头名，不直接返回公共头的秘密值。源码为有限静态检索，可能截断或遗漏，智能体需根据目标继续阅读相关文件。

## 9. 保存计划与生成记录

工具：`testpilot_save_plans`。

| 参数 | 类型 | 必填条件 | 说明 |
|---|---|---|---|
| `project_id` | string | 必填 | 计划上下文返回的 `projectId` |
| `revision` | string | 必填 | 最近一次计划上下文返回的版本 |
| `plans` | array | 必填 | 计划列表，仅记录生成缺口或排除项、仅追加断言时传 `[]` |
| `preview_only` | boolean | 预览时传 true | 校验并返回变更清单和 `previewRevision` |
| `preview_revision` | string | 确认预览时 | 用预览返回的版本替换 `preview_only`，其余内容保持不变 |
| `append_assertions` | object | 只追加断言时 | 指定 `planId` 和 `additions`，先预览再确认 |
| `supplement_batch_id` | string | 基于覆盖率补测时 | 指定采集完整且明细可用的基线批次，先预览再确认 |
| `generation` | object | 新一轮生成时提交 | 生成目标、范围摘要、来源和缺口 |
| `adopt_latest_apis` | boolean | 按需 | 明确已复查并采用当前接口定义，默认 false |

同一批次全部通过检查后一起写入；任一计划出错不会只保存其中一部分。响应包含 `saved`、`plans`、`generation` 和更新后的 `revision`。

新建计划省略 `id`，由服务器生成；修改计划保留原 `id`。更新提交完整计划内容，不能将 `plans` 当作局部字段补丁。

### 9.1 generation 生成记录

| 字段 | 说明 |
|---|---|
| `mode` | `selfTest` 或 `testCases`，不能填 `auto` |
| `goal` | 生成目标，1–4000 字符 |
| `summary` | 本轮范围、已处理内容、排除项、未处理范围和依据局限，1–8000 字符 |
| `sources` | 1–100 条实际阅读的来源 |
| `gaps` | 0–200 个尚未自动覆盖的集成场景 |

每个来源：

| 字段 | 说明 |
|---|---|
| `id` | 本轮内唯一、可供计划引用的来源 ID |
| `kind` | `requirement`、`design`、`testCase`、`contract`、`sourceCode` |
| `location` | 文件路径、章节、方法、用例编号或平台链接 |
| `version` | 实际版本；未知时明确写“未知” |
| `excerpt` | 支撑设计的原始依据摘录 |

每个缺口含 `scenario`、`reason`、`impact`。缺少文件或账号但可形成完整计划时，应先声明待补参数；确实无法形成自动流程的集成场景才记录为缺口。

只有缺口时也可以保存：

```json
{
  "project_id": "替换为projectId",
  "revision": "替换为计划上下文revision",
  "generation": {
    "mode": "selfTest",
    "goal": "验证存储文件缺失后的业务处理",
    "summary": "以下为缺口记录结构示例，实际使用时替换为真实读取的来源和结论。",
    "sources": [
      {
        "id": "R1",
        "kind": "requirement",
        "location": "替换为实际需求文件及章节",
        "version": "未知",
        "excerpt": "替换为实际读取的文件缺失处理要求"
      }
    ],
    "gaps": [
      {
        "scenario": "源文件在解析前丢失",
        "reason": "当前接口库没有可控的存储故障注入及恢复能力",
        "impact": "不能自动证明文件丢失处理和恢复结果"
      }
    ]
  },
  "plans": []
}
```

全部输入均不属于集成范围时，也可保存 `plans: []`、完整来源和范围摘要，`gaps: []`；摘要中写明排除项和理由，不编造集成场景或缺口。不提供 `generation` 时，不能保存空计划数组。

### 9.2 design 计划设计摘要

本轮带 `generation` 保存的每条计划都应提供 `design`：

| 字段 | 说明 |
|---|---|
| `scenario` | 一个明确业务场景 |
| `preconditions` | 前置条件 |
| `operations` | 关键操作及业务顺序 |
| `expectedResult` | 可观察预期 |
| `basis` | `requirement`、`design`、`testCase`、`contract` 或 `implementation` |
| `sourceIds` | 本轮 `generation.sources` 中存在且不重复的来源 ID |
| `pendingConfirmations` | 尚待确认的业务规则列表；非空时允许保存但阻止执行 |

`basis: "implementation"` 对应 `sources.kind: "sourceCode"`；其他依据类型需存在同类型来源。`testCases` 模式的生成记录和每条计划都须关联原始 `testCase` 来源。

保存校验检查结构、引用和类型一致性，不自动证明预期或源码分析的业务正确性。

### 9.3 补测预览与确认

在完整的保存请求中带上 `preview_only: true` 返回差异和 `previewRevision`。采集后补测同时传入 `supplement_batch_id`，限制旧计划仅追加数据组与映射。核对内容后，原样提交其余参数并以 `preview_revision` 替换 `preview_only`。版本或内容变化后须重新预览。

## 10. 计划、参数和步骤结构

生成记录的 `points` 保存带来源的功能测试点。计划的 `checks` 将测试点映射到具体组、步骤和从 0 开始的断言序号。创建步骤的 `resource` 关联新 ID 与清理策略。字段和场景见[智能回归与测试数据管理](TestPilot智能回归与测试数据管理.md)。

### 10.1 计划字段

| 字段 | 说明 |
|---|---|
| `id` | 新建省略，更新保留；合法字符为字母、数字、下划线、短横线，最长 64 字符 |
| `name` | 必填，1–120 字符 |
| `category` | 业务分类，建议填写，最长 60 字符 |
| `description` | 目的、依据、前提、副作用及局限，最长 4000 字符 |
| `environmentId` | 必填，当前项目中的有效环境 ID |
| `parameters` | 可由用户后续填写的参数列表 |
| `steps` | 必填，1–100 个顺序步骤 |
| `generationId` | 已有关联生成记录；新一轮生成时由服务器设置 |
| `design` | 场景、操作、预期和来源摘要 |
| `setupTemplate` | 用 `name` 和 `lastStepId` 指定可复用的前置步骤范围 |
| `useSetupFrom` | 新计划引用同项目、同环境的来源计划 ID。预览展开的准备和清理步骤，保存后为独立副本，不继承参数值或文件 |

一条计划一个场景。相同步骤、身份和清理流程可复用公共输入和断言。提前终止、切换身份或改变清理方式的分支拆为独立计划。各计划与各组之间均不共享提取变量。

#### 多组数据

以下片段来自独立样例。计划须已声明整数参数 `library` 和步骤 `get`，请求查询参数引用 `{{library}}`，公共断言检查 HTTP 200。

```json
{
  "dataRowsVersion": 1,
  "dataRows": [
    {
      "id": "d1", "name": "标准查询", "enabled": true,
      "goal": "验证第一个出口", "evidence": "CoverageSample Catalog.Query",
      "values": { "library": 1 },
      "assertions": { "get": [{ "kind": "jsonPath", "path": "$.result", "operator": "equals", "expected": "standard" }] }
    },
    {
      "id": "d2", "name": "自定义查询", "enabled": true,
      "goal": "验证另一出口", "evidence": "CoverageSample Catalog.Query",
      "values": { "library": 2 },
      "assertions": { "get": [{ "kind": "jsonPath", "path": "$.result", "operator": "equals", "expected": "custom" }] }
    }
  ]
}
```

- 每条计划最多 50 组，全部启用组最多展开 1,000 步。编辑保持原 ID，复制分配新 ID。维护已有分组计划须显式提交版本和完整分组。无版本数据先展示转换差异，用户确认后在 `testpilot_save_plans` 顶层传 `confirm_conversion: true`。
- `values` 只填已声明的差异参数，大小写一致。省略键继承公共值，`null` 清空，`""` 表示空字符串。文件使用公共参数，读取到的 `storedFile: true` 引用原样交回同一计划的同名参数。角色凭据由环境提供。
- `assertions` 按步骤 ID 追加，公共断言始终执行。差异预期可以引用组参数。负例用 `allowInvalidInputSteps` 指定步骤并保留明确的失败断言。真实数据或预期未知时在组内 `pendingConfirmations` 字符串数组列出，选中该组时阻止执行。
- `{{runKey}}` 可嵌入字符串参数，组内固定，换组或重跑时重新生成。写操作仍须确认数据隔离与清理策略。

不要提交 `manual`、步骤级 `scenario` 或 JavaScript 前后置脚本；这些不是当前版本的计划编排方式。无法自动完成的必要流程应保留为生成缺口，不能删除后声称完整覆盖。

### 10.2 参数 parameters

```json
{
  "parameters": [
    {
      "name": "targetLibrary",
      "description": "本次导入的目标库，按实际业务选择",
      "type": "string",
      "value": null,
      "choices": []
    },
    {
      "name": "sourceFile",
      "description": "符合导入模板的真实测试文件，由网页选择",
      "type": "file",
      "value": null
    }
  ]
}
```

参数名匹配 `^[A-Za-z_][A-Za-z0-9_]*$`，同计划内不重复。支持 `auto`、`string`、`integer`、`number`、`boolean`、`object`、`array`、`file`。

`value: null` 表示待补，可以保存但通常阻止执行。数字、布尔、数组和对象用对应 JSON 类型；`choices` 提供允许值。字符串参数支持内置的 `{{runKey}}`，不能继续引用其他参数。

整值引用 `"{{count}}"` 可保留其数字类型；`"prefix-{{count}}"` 属于字符串拼接。请求输入及断言 `expected` 都支持变量替换。

### 10.3 步骤字段

| 字段 | 说明 |
|---|---|
| `id` | 计划内唯一的步骤 ID |
| `apiId` | 已导入接口 ID，从接口库读取 |
| `name` | 步骤名称 |
| `kind` | 默认 `api` 为普通接口请求，`download` 为 GET 下载检查 |
| `validateResponse` | 按实际状态码和 OpenAPI 响应定义检查 JSON 结构，业务成功码和关键字段仍需单独断言 |
| `attachment` | 指定下载内容格式 `csv`、`xlsx` 或 `zip`，见第 13.4 节 |
| `lookup`、`onlyWhenCreated` | 允许复用时先 GET 查询，唯一匹配才复用，空数组才执行紧邻的 POST 创建，多条匹配阻断。新建专用的配置步骤用 `onlyWhenCreated` 指向创建步骤 |
| `resource` | 记录创建的资源 ID 和保留或清理策略。不得清理复用的已有数据 |
| `transition` | 在同一对象的两次 GET 之间声明操作前后状态，拒绝场景还要断言失败且状态不变 |
| `input` | 请求输入 |
| `extract` | 从 JSON 响应提取后续变量 |
| `assertions` | 每步至少一条明确断言 |
| `allowInvalidInput` | 有依据的非法输入负例设为 true，仍须明确失败断言 |
| `alwaysRun` | 普通步骤失败后仍尝试的清理步骤；用户取消后不执行 |
| `poll` | GET 有界轮询配置 |

`input` 可包含 `query`、`path`、`headers`、`cookies`、`body`、`auth`。请求体媒体类型取自接口定义，不通过增加任意步骤字段指定。

```json
{
  "input": {
    "path": { "id": "{{orderId}}" },
    "query": { "includeDetails": true },
    "headers": { "X-Trace-Id": "{{traceId}}" },
    "cookies": { "sessionId": "{{sessionId}}" },
    "body": { "reason": "{{cancelReason}}" }
  }
}
```

此处仅展示各输入容器的结构，实际步骤按接口定义选用，不能无依据地给 GET 增加请求体。

### 10.4 提取变量

```json
{
  "extract": [
    { "name": "orderId", "jsonPath": "$.data.id" }
  ]
}
```

同计划后续步骤可用 `{{orderId}}`。创建接口能返回的数据优先提取，不能用手填 ID 替代“创建 → 提取 → 查询或更新”的关联流程。

路径读取为简化实现，常用形式为 `$.data.id`、`$.data.items[0].id`；不提供完整 JSONPath 的通配符、过滤表达式等能力。提取必需值时增加 `exists` 或明确值断言，避免仅声明提取却没有验证结果存在。

### 10.5 断言

| 字段 | 可选值或含义 |
|---|---|
| `kind` | 工具 schema 提供 `httpStatus`、`jsonPath`、`contains` |
| `path` | `jsonPath` 类型使用的响应字段路径 |
| `operator` | `equals`、`notEquals`、`exists`、`contains`、`greaterThan` |
| `expected` | 原生 JSON 预期值，或变量整值引用 |
| `message` | 失败时便于理解的检查说明 |

常规计划使用 `httpStatus` 和 `jsonPath`。字段或数组包含判断使用 `kind: "jsonPath"`、`operator: "contains"`。全文判断使用 `kind: "contains"` 和非空字符串 `expected`，`equals` 与 `contains` 都要求命中，`notEquals` 要求未命中。缺失的 JSON 路径不会通过与 null 相等或与其他值不相等的检查，`exists` 要求值存在且非 null。

接口标记 `requestBodyRequired` 时，正例必须提供 `input.body`，省略和显式 null 都会被拒绝。故意漏传的负例应设置 `allowInvalidInput` 并提供明确的失败断言。断言预期使用进入步骤时的变量，随后才发布响应提取值。已成功提取的资源 ID 可以供后续清理使用。

```json
{
  "assertions": [
    { "kind": "httpStatus", "operator": "equals", "expected": 200 },
    { "kind": "jsonPath", "path": "$.code", "operator": "equals", "expected": 0 },
    { "kind": "jsonPath", "path": "$.data.id", "operator": "exists" },
    { "kind": "jsonPath", "path": "$.data.count", "operator": "greaterThan", "expected": 0 }
  ]
}
```

响应字段和业务码均须以实际契约为准；`code: 0` 不是工作台对所有业务服务的固定成功约定。不能只用 HTTP 200 证明业务成功，也不能从当前接口响应倒推正确预期。

预期非 2xx 时，必须有 `kind: "httpStatus"`、`operator: "equals"` 和确切数字状态码。故意缺参或类型非法还需 `allowInvalidInput: true`；该标记不免除变量、路径构造和失败断言等其他检查。

## 11. 完整计划保存示例

下面是“创建临时记录 → 按提取 ID 查询 → 删除临时记录”的完整参数结构。路由、契约及来源均为虚构教学示例，不代表当前接口库存在；实际保存前必须替换为真实 API ID、环境、源码或需求来源和预期。

示例约定创建返回 HTTP 201 及 `data.id`，查询返回 HTTP 200 及 `data.id/name`，删除返回 HTTP 204。只有明确允许删除的隔离测试数据才能采用此清理流程；要求保留业务数据的场景应按实际授权保留。

调用 `testpilot_save_plans`：

```json
{
  "project_id": "替换为计划上下文projectId",
  "revision": "替换为计划上下文revision",
  "generation": {
    "mode": "selfTest",
    "goal": "验证临时记录创建后可读取且名称保持一致",
    "summary": "虚构教学示例：覆盖创建、查询和隔离数据清理，不代表真实项目已分析。",
    "sources": [
      {
        "id": "C1",
        "kind": "contract",
        "location": "教学示例契约，使用时替换为实际契约位置",
        "version": "示例v1",
        "excerpt": "创建返回201及data.id；查询返回200及data.id/name；删除返回204。"
      }
    ],
    "gaps": []
  },
  "plans": [
    {
      "name": "临时记录创建查询及清理",
      "category": "临时记录",
      "description": "会创建并删除一条隔离测试记录。真实名称待用户填写；创建后的ID从响应提取。",
      "environmentId": "替换为有效环境ID",
      "design": {
        "scenario": "创建后按ID读取同一条记录",
        "preconditions": "测试环境可用，认证已配置，允许创建和删除隔离测试记录",
        "operations": "创建记录，提取ID，按ID查询并验证名称，最后删除本次记录",
        "expectedResult": "查询返回同一ID及原名称，清理返回204",
        "basis": "contract",
        "sourceIds": ["C1"],
        "pendingConfirmations": []
      },
      "parameters": [
        {
          "name": "recordName",
          "description": "本次隔离测试记录的名称，填写后再执行",
          "type": "string",
          "value": null
        }
      ],
      "steps": [
        {
          "id": "create",
          "apiId": "POST:/api/demo/items",
          "name": "创建临时记录",
          "kind": "api",
          "input": { "body": { "name": "{{recordName}}" } },
          "extract": [
            { "name": "recordId", "jsonPath": "$.data.id" }
          ],
          "assertions": [
            { "kind": "httpStatus", "operator": "equals", "expected": 201 },
            { "kind": "jsonPath", "path": "$.data.id", "operator": "exists" }
          ]
        },
        {
          "id": "read",
          "apiId": "GET:/api/demo/items/{id}",
          "name": "查询并核对持久化结果",
          "kind": "api",
          "input": { "path": { "id": "{{recordId}}" } },
          "extract": [],
          "assertions": [
            { "kind": "httpStatus", "operator": "equals", "expected": 200 },
            { "kind": "jsonPath", "path": "$.data.id", "operator": "equals", "expected": "{{recordId}}" },
            { "kind": "jsonPath", "path": "$.data.name", "operator": "equals", "expected": "{{recordName}}" }
          ]
        },
        {
          "id": "cleanup",
          "apiId": "DELETE:/api/demo/items/{id}",
          "name": "删除本次创建的临时记录",
          "kind": "api",
          "alwaysRun": true,
          "input": { "path": { "id": "{{recordId}}" } },
          "extract": [],
          "assertions": [
            { "kind": "httpStatus", "operator": "equals", "expected": 204 }
          ]
        }
      ]
    }
  ]
}
```

保存后记录 `plans[].id`，刷新网页补充 `recordName` 并保存输入，再校验。保存成功不会自动运行该计划。

`alwaysRun` 代表尝试清理，不保证清理成功；前序创建没有获得 ID 时，清理可能因缺变量而失败。用户取消后不再运行清理，已发生的业务写入不会自动回滚。

## 12. 校验、执行、查询与停止

网页批次完成后，可从运行的 `scope.batchId` 取得批次 ID。使用 `testpilot_execution` 查询批次时传以下参数，每页最多返回 100 行，按 `total` 递增 `offset`。普通批次的 `coverage.status` 为 `not_collected`。

```json
{ "action": "get", "project_id": "项目ID", "batch_id": "批次ID", "offset": 0 }
```

补测前核对构建、采集规则、环境和数据基线，结合源码列出触发条件、依赖数据、变更和重复项，保留原有人工预期。确认变更后再保存。受控采集从网页批量执行发起，MCP 不接收启动命令。详见[样例与限制](TestPilot多组数据与覆盖率验收.md)。

### 12.1 就绪校验

调用 `testpilot_validate_plan`：

```json
{
  "project_id": "替换为项目ID",
  "plan_id": "替换为已保存计划ID"
}
```

返回结构：

```json
{
  "projectId": "示例项目ID",
  "planId": "示例计划ID",
  "environmentId": "local",
  "baseUrl": "http://127.0.0.1:8001",
  "revision": "本次校验返回的执行版本",
  "valid": false,
  "errors": ["待补参数 recordName：本次隔离测试记录的名称，填写后再执行"]
}
```

检查包括环境、参数、文件、接口、变量来源、断言结构、接口复查标记、业务待确认事项和不支持的旧计划结构。`valid: true` 表示就绪检查通过，不表示请求已发出。

`testpilot_validate_plan` 和 `testpilot_execute_plan` 均接受可选的 `data_row_ids`。仅重跑第二组时，两次调用都传 `"data_row_ids": ["d2"]`，执行时携带本次校验返回的 `revision`。省略选择会使用全部启用组。空数组、重复、停用或不存在的 ID 会被拒绝。校验同时返回 `scope.selectedIds`、`scope.enabledRows`、环境与计划版本和 `totalSteps`。计划、环境或选择发生变化须重新校验与确认。

集中准备可修改公共参数、所选环境和已有组的差异输入。公共认证从各自所选环境继承。

### 12.2 明确启动执行

只有用户明确要求执行时，调用 `testpilot_execute_plan`：

```json
{
  "plan_id": "校验返回的planId",
  "project_id": "校验返回的projectId",
  "revision": "校验返回的revision"
}
```

先确认最近一次校验通过，并核对项目、环境和目标地址。这里的版本只用于执行。切换项目、修改计划或更新相关环境后要重新校验并确认，不能直接拿保存计划的版本启动。

工具自动再做执行前检查，成功后返回 `executionId`、`status`、`name`。它启动后台任务，不等待整条业务流程完成。

关闭页面或断开 MCP 不等于停止任务；工作台服务持续运行时，后台任务可以继续执行。

### 12.3 查询进度和最终报告

调用 `testpilot_execution`：

```json
{
  "project_id": "替换为项目ID",
  "action": "get",
  "execution_id": "替换为executionId"
}
```

关注任务 `status`、`error` 及 `run`；运行报告内关注 `passed`、`status`、当前步骤、`steps` 中的断言和错误。运行尚未产生报告时，`run` 可能为空。

单计划任务的主要状态包括 `running`、`passed`、`failed`、`cancelled`、`interrupted`。成功结论应结合 `run.passed` 及各步骤结果；不能将“取得 executionId”当作通过。

`persistencePending: true` 表示写入尚未完成。文件暂时不可写时后台只重试保存。请继续查询，不要再次提交计划。服务重启会将未落盘的运行任务标记为中断，需核实远端状态。

从完成任务的 `run.id` 获取运行记录 ID 后，可以读取历史报告：

```json
{
  "project_id": "替换为项目ID",
  "action": "get",
  "run_id": "替换为run.id"
}
```

`executionId` 是后台任务 ID，`run.id` 是一次运行报告 ID，不可混用。传入 `execution_id` 时优先按任务读取；历史记录也受当前项目和保留范围限制。

网页“执行记录”可以查看详情并导出 HTML 报告；“总览”展示每条计划最近一次完整范围的结果，局部运行在历史中单列。网页支持批量执行入口，当前 9 个 MCP 工具仍通过 `execute_plan` 执行单条计划。

### 12.4 停止任务

```json
{
  "project_id": "替换为项目ID",
  "action": "stop",
  "execution_id": "替换为executionId"
}
```

`stopped: true` 表示已请求停止，仍需继续查询最终状态。`stopped: false` 时结合 `status` 检查任务是否已结束、正在停止或找不到。停止会请求取消当前调用并阻止后续请求，但服务端已经收到的操作可能已生效；不能将停止视为数据库或文件事务回滚。

服务重启会将未结束任务标记为中断。重新执行前先核对业务端已经产生的数据和状态，避免重复写入。

### 12.5 历史分析、诊断与补测

用 `testpilot_execution` 传 `action=audit` 和 `project_id`，可指定 `plan_id`，按 `offset` 每页读取 50 条。逐组对照需求、源码和可用报告，复核弱断言、写入后未复查等提示。规则初筛不能直接判定业务是否已验证。

仅追加检查时，用 `testpilot_get_plan_context` 获取当前版本，再用 `testpilot_save_plans` 提交 `plans=[]`、`append_assertions` 和 `preview_only=true`。展示新增断言和依据，确认后换用 `preview_revision` 保存。详见[测试有效性与数据准备](TestPilot测试有效性与数据准备.md)中的请求示例、数据准备模板和状态流转规则。

`testpilot_execution` 继续要求 `project_id`。通过 `history` 选择运行或批次，`compare` 传入 `baseline_id` 及目标 `run_id` 或 `batch_id`。失败时用 `diagnose` 取证，再用 `record_diagnosis` 携带诊断版本和结论回写。

`impact` 支持工作区、指定提交和两版本间的变更分析。`resources` 只列出准备步骤与创建记录，手动清理需要到网页确认。`quality` 返回生成范围内的功能测试点和断言证据。`gaps` 按采集批次读取未命中行与分支。详见[动作参数与调用示例](TestPilot智能回归与测试数据管理.md)。

## 13. 认证、文件、轮询与下载

### 13.1 公共 token 与请求头覆盖

正常流程优先使用环境公共认证头，无需为每条计划重复声明 token 参数。同名请求头覆盖不区分大小写：

| 步骤输入 | 行为 |
|---|---|
| 未提供该请求头 | 继承环境公共值 |
| 提供非空值 | 替换环境同名值 |
| 显式空字符串 | 移除环境同名值，可用于有依据的未认证负例 |
| 显式失效值 | 使用该失效值，不自动换回有效认证 |

例如业务实际读取自定义 `token` 时，未认证负例使用：

```json
{
  "input": {
    "headers": { "token": "" }
  }
}
```

同时按真实契约填写失败断言，必要时设置 `allowInvalidInput: true`。仅省略步骤头会继续继承公共认证，不能证明未登录行为。

标准 Bearer 认证的结构为：

```json
{
  "input": {
    "auth": { "type": "bearer", "token": "{{accessToken}}" }
  }
}
```

Basic 认证使用 `type: "basic"`、`username`、`password`。选择业务实际认证方式，避免同一步混配相互覆盖的认证输入。

旧计划仅用于敏感请求头整值占位符的 null 参数，在满足继承条件时可以使用环境同名公共头；继承值不写回计划参数。参数同时用于正文、查询或断言，环境值有冲突，或用户已经填写明确值时，不适用这种自动继承。

### 13.2 文件上传

智能体声明 `type: "file"`、`value: null`，在 multipart 请求体对应字段中引用：

```json
{
  "input": {
    "body": {
      "file": "{{sourceFile}}",
      "library": "{{targetLibrary}}"
    }
  }
}
```

接口定义的请求媒体类型必须是相应 multipart 类型，字段名也以真实接口为准。用户在网页选文件并保存后，文件参数内部保存为 `fileName`、`contentType`、`base64`；执行时还原字节发送。

传入 `D:\data\sample.xlsx` 字符串不会让运行器读取磁盘内容。文件修改后需要重新选择。大文件使用网页准备输入，不通过 MCP 消息传输 Base64。

单文件上限为 50,000,000 字节；网页准备输入请求总上限为 100,000,000 字节，包含 Base64 和其他参数。Base64 会增加体积，多文件可能先达到总请求限制；业务服务自身也需允许对应大小。

### 13.3 异步任务轮询

仅 GET 的普通 `api` 步骤可设置：

```json
{
  "poll": {
    "path": "$.data.state",
    "equals": "Completed",
    "failureValues": ["Failed", "Cancelled"],
    "intervalMs": 1000,
    "timeoutMs": 30000,
    "maxAttempts": 30
  }
}
```

状态值必须来源于真实契约或源码。不能通过重复调用创建、转换提交等写接口实现轮询。

间隔范围为 100–60,000 毫秒，超时范围为 100–300,000 毫秒，最多 300 次。省略可选值时默认间隔 1000 毫秒、超时 30,000 毫秒、最多 60 次。轮询仍须配套最终业务断言。只从达到目标状态的响应提取变量。中间值、失败状态和超时结果不会发布到后续步骤，最终响应缺少声明的提取字段会使步骤失败。

### 13.4 下载检查

GET 下载接口使用 `kind: "download"`。运行器将响应作为字节读取，供断言使用的对象包含：

| 路径 | 含义 |
|---|---|
| `$.size` | 字节数 |
| `$.sha256` | SHA-256 摘要 |
| `$.contentType` | 响应媒体类型 |
| `$.fileName` | 从 Content-Disposition 取得的文件名；未提供时默认为 `download` |
| `$.content.headers.A`、`$.content.rowCount`、`$.content.rows[0].A` | 声明 CSV 或 XLSX 附件后检查表头、数据行数和首行关键值。XLSX 可用 `attachment.sheet` 指定工作表 |
| `$.content.count`、`$.content.entries[0].name` | 声明 ZIP 附件后检查条目数和文件名，也可检查条目的 `size`、`sha256` |

例如 `jsonPath: $.size` 配合 `greaterThan: 0` 可以检查非空。下载和普通响应读取均最多 2,000,000 字节；超限会失败。非空、名称或摘要检查不等于文件业务内容、模型结构或 CAD 几何正确。

## 14. 修改已有计划与处理接口变更

### 14.1 修改已有计划

1. `get_plan_context` 传 `plan_id`，读取完整计划和最新 `revision`。
2. 保留原 `id`、参数、来源关联和不涉及本次修改的业务流程。
3. 修改需要调整的步骤或预期，提交完整计划到 `save_plans`。
4. 使用保存响应中的更新版本继续操作，再调用 `validate_plan`。

维护原计划时不必新建一轮生成记录；保留 `generationId` 和 `design`。旧客户端省略关联时服务器有继承兼容逻辑，但不能据此故意丢掉原来源。新建生成记录时，相关计划需要重新关联本轮来源 ID。

### 14.2 接口变更后复查

应用扫描后，相关计划可能出现 `needsReview` 和 `reviewReasons`：

1. 先读取旧计划，理解原接口快照和原业务目标。
2. 查询当前接口定义，比较路由、参数、响应和认证变化。
3. 若原接口已删除，使用现有 `api_ids` 获取设计上下文，不能继续把已删除 ID 当作现有接口。
4. 完成修改和复查后，保存时传 `adopt_latest_apis: true`。
5. 重新校验，再按用户意图决定执行。

默认更新会继承已有接口快照及复查状态。`adopt_latest_apis` 是已完成复查的声明，不能用来绕过实际核对；客户端提供的接口快照也不会直接被信任。

### 14.3 revision 冲突

计划上下文版本覆盖接口、schema、环境、计划和生成记录。即使本次只改一条计划，期间其他页面或智能体修改了这些内容，也可能导致保存被拒绝。

发生冲突时重新获取上下文，把本次修改合并到最新内容，再保存。不要反复提交旧版本，也不要猜测或手写 `revision`。说明补充版本、计划保存版本和网页准备输入版本用途不同，不能混用。

## 15. 可复制的智能体任务指令

### 15.1 首次扫描并生成

> 使用 TestPilot MCP 扫描 D:\Projects\OrderService，检查预览后应用。根据该项目需求、设计和源码生成订单取消的集成自测计划，覆盖主流程、状态限制、权限和重复操作。保留完整业务链路，真实账号和文件留待填写。通过 MCP 保存生成记录、计划和真实缺口并校验，先不要执行。

### 15.2 从已有用例生成

> 读取 D:\Cases\订单取消用例.xlsx，筛选其中的接口集成测试，保留用例编号、版本和原预期。结合项目源码编排并通过 TestPilot MCP 保存；排除项写范围摘要，无法自动覆盖的集成场景保留缺口。先不要执行。

### 15.3 全量补充说明

> 通过 TestPilot MCP 补充当前项目的缺失说明，覆盖接口、请求和全部响应字段。逐接口读取源码证据并保存，已有正式说明保留；完成后汇总实际 added、证据不足项和失败项。

### 15.4 只修改指定计划

> 请用 TestPilot 直接修改已有的“Excel导入主流程”计划，增加目标库选择，保留其他业务逻辑。导入数据持续保留，不添加删除清理。保存并校验，先不要执行。

### 15.5 保留必要但暂不支持的测试

> 复查文件缺失测试。能自动编排的部分保留；当前无法实现的故障准备、业务验证和恢复要求写入生成缺口，说明依据、缺少能力及影响，不要删掉后声称覆盖。通过 MCP 保存，先不要执行。

### 15.6 明确执行

> 先校验“订单取消主流程”计划，确认使用测试环境且输入齐全后执行。查询到最终状态，汇总失败步骤、断言和实际副作用；不要自动修改预期或删除业务数据。

### 15.7 只分析历史报告

> 请列出“订单取消主流程”的执行时间和结果，让我选一次。根据报告分析失败原因，区分环境、业务接口、测试输入和断言问题，先不要重跑。

## 16. 协议调试与返回结果

本节用于连接排错及客户端开发。普通使用直接让智能体调用工具即可。

### 16.1 读取启用状态

```powershell
$workbenchBase = 'http://127.0.0.1:17881'
Invoke-RestMethod -Uri "$workbenchBase/api/testpilot/mcp/config" -Method Get
```

返回 `enabled` 和 `endpoint`。如果未启用，通过网页“MCP”页面启用并复制配置。

### 16.2 只读连接检查

以下请求不创建计划，也不发送业务请求：

```powershell
$rpcEndpoint = 'http://127.0.0.1:17881/api/testpilot/mcp'
$initializeRequest = @{
    jsonrpc = '2.0'
    id = 1
    method = 'initialize'
    params = @{
        protocolVersion = '2024-11-05'
        capabilities = @{}
        clientInfo = @{ name = 'manual-check'; version = '1.0' }
    }
} | ConvertTo-Json -Depth 10
Invoke-RestMethod -Uri $rpcEndpoint -Method Post -ContentType 'application/json' -Body $initializeRequest
```

上例请求 `2024-11-05`，服务端返回同一协议版本、`serverInfo.name: "testpilot"`、工具能力及说明。

TestPilot 的 `initialize` 支持协商 `2024-11-05`、`2025-03-26`、`2025-06-18` 和 `2025-11-25`。请求其中任一版本时原样返回。版本未知、缺失或类型错误时，TestPilot 默认返回 `2025-11-25`。客户端应先确认能使用返回的版本，再继续调用工具。

查看服务实际工具名及 schema：

```powershell
$toolListRequest = @{
    jsonrpc = '2.0'
    id = 2
    method = 'tools/list'
} | ConvertTo-Json -Depth 5
$toolListResponse = Invoke-RestMethod -Uri $rpcEndpoint -Method Post -ContentType 'application/json' -Body $toolListRequest
$toolListResponse.result.tools | Select-Object name, description
```

支持的协议方法还包括 `notifications/initialized`、`ping` 和 `tools/call`。stdio 消息以 UTF-8 JSON 行传输，每行一个 JSON-RPC 对象。

### 16.3 完整 tools/call 示例

```json
{
  "jsonrpc": "2.0",
  "id": 3,
  "method": "tools/call",
  "params": {
    "name": "testpilot_get_apis",
    "arguments": { "project_id": "替换为项目ID", "offset": 0, "limit": 20 }
  }
}
```

工具成功时，JSON-RPC `result` 包含 `isError: false`、`content` 文本内容，以及承载实际对象的 `structuredContent`。

工具处理异常时，HTTP 请求仍可能成功，并返回 `result.isError: true` 和错误文本；协议层异常则可能在顶层 `error`。客户端不能只根据 HTTP 200 判断工具成功。

即使工具未报错，还要检查业务结果字段：例如校验的 `valid`、扫描的 `failures`、说明补充的 `added/remaining`、任务的 `status/run.passed`。

## 17. 限制与常见问题

### 17.1 当前主要限制

| 项目 | 限制 |
|---|---|
| MCP 工具数 | 9 个 |
| MCP HTTP 请求体及 stdio 单行 | 2,000,000 字节；需为协议封装预留空间 |
| 扫描预览有效期 | 15 分钟；暂存于内存，服务重启后失效 |
| 同时保留的待确认扫描 | 最多 16 个，过期项会清理 |
| 单批计划保存 | 最多 50 条，总计最多 500 步 |
| 单条计划 | 1–100 步，一个场景 |
| 计划名称 / 说明 / 分类 | 120 / 4000 / 60 字符 |
| 源码设计上下文 | 1–250 个接口；所选接口及其参数、请求和响应递归引用的模型序列化后合计不超过128,000字节 |
| 需求设计摘录 / 变更范围 | 最多100,000 / 30,000字符 |
| 测例文件数与合计文本 | 最多30个；合计100,000字节，内联文本一并计入 |
| 每接口说明补充 | 最多200项；单条说明最多500字符，证据至少8字符 |
| 生成来源 / 缺口 | 每轮最多100个来源、200个缺口 |
| 业务待确认事项 | 每计划最多30条；非空阻止执行 |
| 单文件上传 | 50,000,000字节，经网页选择 |
| 网页准备输入总请求 | 100,000,000字节，包含Base64及其他字段 |
| 响应或下载读取 | 最多2,000,000字节 |
| GET轮询 | 最多300秒、300次；还受单次请求超时约束 |
| 单次业务HTTP请求 | 配置超时60秒，包括响应正文读取 |
| stdio转发等待 | 普通调用2分钟；说明补充工具另作处理；扫描过大时宜缩小范围 |
| 历史保留 | 每项目完整运行报告和任务记录各最多100条，旧记录可能不可读取 |

来源代码静态检索不代表穷尽业务分支；HTTP断言不自动验证数据库内部、文件业务语义或几何正确性。需要额外能力的测试要保留其真实缺口。

### 17.2 排错表

| 现象 | 检查及处理 |
|---|---|
| 客户端连接失败 / Transport closed | 检查主服务运行、端口、桥接DLL路径和环境变量；直接读取启用状态及tools/list定位层次 |
| HTTP 401 | 确认 MCP 已启用。局域网客户端请重新复制包含密钥的配置，关闭再启用会撤销旧密钥 |
| HTTP 403 | 检查客户端和服务器是否在内网、访问地址是否为实际服务器网卡 IP，浏览器请求是否同源 |
| 工具名或字段与文档不同 | 核对运行程序集是否更新，重新复制配置并重连；以服务tools/list为准 |
| 返回client_ai、completed:false | 继续由当前智能体分析并调用save，不需要再配AI服务 |
| 找不到接口 / API ID无效 | 核对当前项目、扫描应用结果及完整分页查询，使用实际接口ID |
| 扫描部分项目失败 | 读取failures，修复构建或扫描条件；不能把成功子项目当作全量成功 |
| 扫描预览不存在或过期 | 重新preview并核对后apply，不复用旧previewId |
| 项目或计划已变化 | 重新获取计划上下文，合并修改后使用最新revision保存 |
| 接口定义或源码已变更 | 重新获取该接口的说明context；不要使用计划保存revision |
| 说明added为0 | 核对target ID、连续源码原文证据、已有说明及剩余项；任务清单本身不算补充 |
| 要求environment_id | 先用空参数读取环境列表；读取设计源码时提供有效环境ID |
| 接口定义过大 | 使用api_ids缩小范围，分批读取并保留未处理范围 |
| testCases模式缺用例 | 提供真实用例文本/文件；无正式用例时使用selfTest |
| 有文件路径却仍不能上传 | 用网页选择并保存文件内容，磁盘路径字符串不能替代文件参数 |
| 公共token已填但仍提示待补 | 检查环境、真实请求头名及参数用途；正文/断言混用、冲突或明确填写值不自动继承 |
| HTTP 200但业务失败 | 核对响应业务码和关键字段，检查实际认证、权限及输入；不能仅凭HTTP状态判断 |
| 缺口或待确认规则阻止执行 | 补充可靠业务依据或所需能力后让智能体维护计划；填写账号无法解决业务规则缺失 |
| 旧计划含无版本数据行、人工步骤或多场景 | 先预览并确认数据行转换。人工步骤或多场景请让智能体整理为独立计划，并保留无法自动完成的缺口 |
| 下载超过2MB | 当前运行器会拒绝，换用有依据的其他验证能力或记录缺口 |
| 停止后数据仍存在 | 已发送操作不会自动回滚；先查业务状态，不盲目重跑或删除 |
| 查询不到执行任务或报告 | 检查当前项目、executionId/run.id是否混用，以及历史是否已超保留范围 |

### 17.3 数据存储位置

项目数据位于工作台根目录的 `data\<项目名>\`，全局设置和索引位于 `data\workspace.json`。“设置 → 项目”显示实际路径。指定 `TESTPILOT_DATA_DIR` 时，使用其 `data` 子目录。

旧版加密工作区首次迁移需要原密钥。新工作区使用明文 JSON，包括测试凭据。关闭工作台后复制整个 `data` 目录即可备份。避免将该目录和备份提交到仓库或作为演示材料分享。

## 18. 源码与其他文档

本文以当前仓库实现为准，便于后续维护时逐项核对：

| 文件 | 核对内容 |
|---|---|
| [TestPilot.Api/Program.cs](../TestPilot.Api/Program.cs) | 监听地址、端口、数据目录、请求超时和重启处理 |
| [Start-TestPilot.ps1](../scripts/Start-TestPilot.ps1) | 启动与运行构建目录 |
| [McpController](../TestPilot.Api/Controllers/McpController.cs)、[McpConfiguration](../TestPilot.Api/Services/Mcp/McpConfigurationService.cs)、[McpStdio](../TestPilot.Api/Infrastructure/Mcp/TestPilotMcpStdio.cs) | HTTP 端点、JSON-RPC、连接配置与 stdio 桥接 |
| [McpTools](../TestPilot.Api/Services/Mcp/Tools/ToolCatalog.cs)、[McpSchema](../TestPilot.Api/Services/Mcp/Tools/PlanSchema.cs)、[McpDispatcher](../TestPilot.Api/Services/Mcp/Tools/McpToolDispatcher.cs) | 九项工具的清单、参数结构与调用分派 |
| [AgentInstructions](../TestPilot.Api/Services/Plans/Generation/TestPilotAgentInstructions.cs)、[CompactPolicy](../TestPilot.Api/Services/Plans/Generation/TestPilotCompactPolicy.cs) | 集成测试边界、现用计划规则和旧结构限制 |
| [PlanGeneration](../TestPilot.Api/Services/Plans/Generation/PlanGenerationService.cs)、[PlanContext](../TestPilot.Api/Services/Plans/Generation/TestPilotPlanContext.cs)、[GenerationPolicy](../TestPilot.Api/Services/Plans/Generation/TestPilotGenerationPolicy.cs) | 测例与相关源码、版本检查、生成依据和原子保存 |
| [Scans](../TestPilot.Api/Services/ApiCatalog/TestPilotScans.cs)、[ProjectScanner](../TestPilot.Api/Services/ApiCatalog/TestPilotProjectScanner.cs) | 项目发现、构建导出、扫描预览、提交及变更影响 |
| [DescriptionService](../TestPilot.Api/Services/ApiCatalog/Descriptions/TestPilotDescriptionService.cs)、[DescriptionSchemas](../TestPilot.Api/Services/ApiCatalog/Descriptions/TestPilotDescriptionSchemas.cs)、[SourceReader](../TestPilot.Api/Services/ApiCatalog/Descriptions/TestPilotSourceReader.cs) | 说明上下文、响应结构、源码证据与保存 |
| [Runner](../TestPilot.Api/Services/Executions/Engine/TestPilotRunner.cs)、[Validator](../TestPilot.Api/Services/Executions/Engine/TestPilotValidator.cs)、[RequestBuilder](../TestPilot.Api/Services/Executions/Engine/TestPilotRequestBuilder.cs) | 计划流程、就绪检查、请求与响应读取 |
| [Variables](../TestPilot.Api/Services/Executions/Engine/TestPilotVariables.cs)、[Assertions](../TestPilot.Api/Services/Executions/Engine/TestPilotAssertions.cs)、[Polling](../TestPilot.Api/Services/Executions/Engine/TestPilotPolling.cs)、[FileHandler](../TestPilot.Api/Services/Executions/Engine/TestPilotFileHandler.cs) | 变量、断言、步骤轮询与文件处理 |
| [EnvironmentInputs](../TestPilot.Api/Services/Executions/Engine/TestPilotEnvironmentInputs.cs)、[RoleCredentials](../TestPilot.Api/Services/Executions/Engine/TestPilotRoleCredentials.cs) | 环境认证头继承与角色选择 |
| [Executions](../TestPilot.Api/Services/Executions/TestPilotExecutions.cs)、[Suites](../TestPilot.Api/Services/Executions/TestPilotSuites.cs) | 后台任务、顺序执行、查询和停止 |
| [Preparation](../TestPilot.Api/Services/Preparations/PreparationService.cs)、[UploadLimits](../TestPilot.Api/Common/TestPilotUploadLimits.cs) | 网页参数准备、版本检查、批量保存及文件限制 |

[项目结构与维护指南](项目结构.md) 列出了每个工具的调用路径和对应页面。

其他说明：[项目README](../README.md)、[项目结构](项目结构.md)、[MCP 演示提示词](TestPilot-MCP演示提示词.md)。
