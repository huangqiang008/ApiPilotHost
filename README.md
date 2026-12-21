# TestPilot AI 自动化测试平台

## 测试有效性与数据准备

从总览进入「测试有效性审查」或「测试数据管理」，从计划详情复制智能体任务。支持审查后只追加断言、OpenAPI 响应结构校验、CSV/XLSX/ZIP 下载断言、按条件查找或创建数据、准备模板和状态流转检查。见[操作与示例](docs/TestPilot测试有效性与数据准备.md)。

## 工程与连接

使用 [TestPilot.slnx](TestPilot.slnx) 打开解决方案。默认工作台由 TestPilot.Api 提供。Vue 前端的开发和预览方式见 [TestPilot.Web](TestPilot.Web/README.md)。

MCP 服务名为 `testpilot`。本机和局域网用户登录工作台后，都可以在 MCP 页面启用服务并生成客户端配置。部署 IP 或端口变化后，请重新生成配置、重新加载客户端并检查 9 个 `testpilot_` 工具。

### 局域网服务器部署

使用 Visual Studio 发布时，右键 `TestPilot.Api`，选择文件夹、Release、框架依赖、可移植，关闭单文件和裁剪。Windows 服务和 Linux 容器共用这份发布目录。具体安装、账号初始化、持久化和更新步骤见[测试环境部署](deploy/DEPLOY.md)。发布前请检查数据库连接串，避免测试环境误连开发库。

1. 将 `ListenAddress` 设为服务器内网 IP 或 `0.0.0.0`，按需设置 `Port`。防火墙仅放行可信内网客户端。无桌面的服务器可在启动前设置环境变量 `TESTPILOT_ACCESS_PASSWORD`，用 `admin` 登录。
2. 在客户端打开服务器地址，例如 `http://192.168.1.10:8001/`，登录后进入 **MCP → 启用并生成配置**。页面使用本次连接的服务器网卡地址。通过回环地址登录时，生成配置后可选择「局域网」。
3. 复制对应配置，替换客户端中原有的 `testpilot` 配置。Codex 和 Cursor 可直接通过 HTTP 连接。Claude Desktop 使用客户端本地的新版桥接程序，需修改 `command` 路径。详见[连接说明](docs/TestPilot-MCP详细使用文档.md)。
4. 项目源码、文件路径、执行环境中的 `localhost` 均以服务器为准。请确保运行服务的账号能读取源码，服务器能访问被测服务。

局域网配置包含共享密钥，具备全部 MCP 工具权限。服务端以明文保存到 `data/mcp-lan.key`。重启后继续使用原密钥，关闭 MCP 会撤销密钥。密钥泄露时关闭并重新启用，再给所有客户端替换配置。更改网页登录密码不会轮换 MCP 密钥。

为兼容已有客户端，服务继续接受 `/api/apiverify` 路径和 `apiverify_` 工具名。新配置使用 `TESTPILOT_DATA_DIR`、`TESTPILOT_ACCESS_PASSWORD`、`TESTPILOT_MCP_URL`，未设置时兼容原有的 `APIVERIFY_DATA_DIR`、`APIVERIFY_ACCESS_PASSWORD`、`API_VERIFY_MCP_URL`。源码运行时仍使用仓库根目录的 `data/`，保留数据库文件名。

## 项目结构

网页负责查看接口、准备输入和执行计划。智能体通过 MCP 读取上下文、补充接口说明并保存计划。两个入口共用同一份工作区数据和执行器。

```text
TestPilot/
├── TestPilot.slnx
├── TestPilot.Api/                 ASP.NET Core Web API
│   ├── Controllers/              HTTP 路由和状态码
│   ├── Services/                 按业务模块划分
│   ├── Repositories/             查询、事务和持久化
│   ├── Requests/  Dtos/  Models/
│   ├── Options/  Infrastructure/  Common/
│   ├── Middlewares/  Filters/  Extensions/
│   ├── Properties/  Program.cs  TestPilot.Api.csproj
│   └── appsettings.json  appsettings.Development.json
├── TestPilot.Web/                 Vue 3、TypeScript 和 Vite
├── TestPilot.Database/            实体、数据库连接和建表
├── tools/TestPilot.Export/        OpenAPI 导出工具
├── scripts/                       构建、启动、预览和发布
├── tests/                         契约、浏览器和集成测试
├── docs/                          设计文档、使用说明和 OpenAPI 示例
├── data/                          本地工作区数据
└── publish/                       发布产物
```

| 常见维护任务 | 代码入口 |
|---|---|
| 修改 MCP 工具 | [工具清单](TestPilot.Api/Services/Mcp/Tools/ToolCatalog.cs) · [参数结构](TestPilot.Api/Services/Mcp/Tools/PlanSchema.cs) · [调用分派](TestPilot.Api/Services/Mcp/Tools/McpToolDispatcher.cs) |
| 调整智能体生成计划的规则 | [智能体指令](TestPilot.Api/Services/Plans/Generation/TestPilotAgentInstructions.cs) · [上下文与保存](TestPilot.Api/Services/Plans/Generation/PlanGenerationService.cs) · [生成依据校验](TestPilot.Api/Services/Plans/Generation/TestPilotGenerationPolicy.cs) |
| 修改工作台页面 | [导航与页面切换](TestPilot.Web/src/layouts/WorkspaceLayout.vue) · [各页面脚本](TestPilot.Web/src/views/) · [后端接口](TestPilot.Api/Controllers/) |
| 排查计划执行问题 | [任务调度](TestPilot.Api/Services/Executions/TestPilotExecutions.cs) · [预检](TestPilot.Api/Services/Executions/Engine/TestPilotValidator.cs) · [执行流程](TestPilot.Api/Services/Executions/Engine/TestPilotRunner.cs) |

模块职责、9 个 MCP 工具的调用路径、页面与后端路由对应表及回归命令见[项目结构与维护指南](docs/项目结构.md)。

## 测试范围边界

本工具只生成和维护通过公开HTTP接口执行的集成测试，不生成单元测试；开发自测、已有用例转换和后续修改均遵守此边界。

- 纳入业务流程、跨接口数据传递与状态流转，以及HTTP入口与鉴权、数据库、文件/对象存储、队列和外部服务的交互及结果一致性。单接口也可以是集成测试，不按接口数量判断。
- 纯函数、内部方法、mock隔离逻辑、局部算法、字段验证器的空值/长度/类型穷举等单元测试不单独生成计划、不计入集成覆盖。有明确集成价值的HTTP绑定/序列化契约、认证中间件和非法操作后持久数据不变等代表性负例可以保留，须写明集成边界与可观察预期。
- 已有用例先筛选集成范围，原编号和出处保留；排除的单元测试及理由写入生成范围摘要，不改写原预期、不列为待补集成测试。全部不适用时允许保存空计划和带来源的范围摘要，不编造计划或缺口。
- 这是智能体设计边界，保存接口验证结构及依据，不根据名称或步骤数自动判定测试层级；现有历史计划不自动删除。若需清理旧计划，应先列明建议及理由。

当前范围：网页查看和执行，智能体通过MCP准备和维护接口与测试计划。当前智能体直接使用自身模型，不需要为工作台另配AI服务。

## 启动

需要 .NET 10 SDK、Node.js 和 npm。以下命令在仓库根目录用 PowerShell 7 运行。首次整站构建会根据锁文件安装前端依赖。日常开发可用 Visual Studio 打开 `TestPilot.slnx`，将 `TestPilot.Api` 设为启动项目。

```powershell
# 构建 Vue、API、数据库和导出工具，运行契约及启动测试
.\scripts\Build-TestPilot.ps1 -Test

# 本机启动，使用已有工作区
.\scripts\Start-TestPilot.ps1 -ListenAddress 127.0.0.1

# 在 publish 下创建独立版本目录
.\scripts\Publish-TestPilot.ps1
```

源码运行时 API 从同级 `TestPilot.Web/dist` 提供页面。单独运行 `dotnet build TestPilot.slnx` 只编译 .NET 项目。前端热更新和隔离预览见 [Web 开发说明](TestPilot.Web/README.md)。

**部署前请检查监听地址。** 默认监听 `0.0.0.0`。本机和局域网访问工作台均需登录。仅供本机使用时设为 `127.0.0.1`。从发布目录运行 `dotnet TestPilot.Api.dll`，更新版本时保留数据目录。源码扫描需安装 .NET SDK 并先还原目标项目依赖。

打开 http://127.0.0.1:17881 。页面顶部可切换项目和刷新智能体保存的内容。

Web 项目的 Debug 输出在 `TestPilot.Api/bin/Web/Debug/net10.0`。若要新增长期运行的 MCP 客户端，建议使用独立发布目录中的桥接程序，避免客户端锁住 VS 调试文件。

端口与监听地址可在仓库中的 `TestPilot.Api/appsettings.json`配置，修改后重启生效。例如开启局域网并使用18080端口：

```json
{
  "Port": 18080,
  "ListenAddress": "0.0.0.0"
}
```

按 F5 启动时，服务从 `TestPilot.Api/appsettings.json` 读取监听地址和端口。省略这两项时仅监听本机 `127.0.0.1:17881`。命令行参数、环境变量和 `appsettings.{环境名}.json` 可依次覆盖基础配置，命令行参数优先级最高。修改端口后，请同步调整 `TestPilot.Api/Properties/launchSettings.json` 的 `applicationUrl`，并在 MCP 页重新生成对应端口的配置。

也可以临时用脚本开启局域网访问。

```powershell
.\scripts\Start-TestPilot.ps1 -Port 18080 -ListenAddress 0.0.0.0
```

## 工作台登录

首次启动时，在服务所在电脑打开 `http://127.0.0.1:17881/`，端口按启动配置调整。创建工作台账号时，密码必填，长度和字符组合不限，创建后自动登录。局域网用户需等待本机初始化完成，再使用同一个账号登录。顶部导航栏显示账号和退出入口。默认会话有效期为 8 小时。当前工作台共用一个账号，业务请求仍使用各环境的角色凭据。

- 已配置 `TESTPILOT_ACCESS_PASSWORD`、旧版 `APIVERIFY_ACCESS_PASSWORD` 或启动参数 `-AccessPassword` 时，使用账号 `admin` 和配置的密码登录。该设置优先于本机创建的账号，重启服务需重新登录。移除配置后恢复本机账号，若无账号则进入首次创建流程。
- 本机创建的账号保存在 `data/workspace-account.json`，只记录用户名、加盐密码哈希和会话版本。请随工作区保留此文件。需要重置账号时，由部署维护人员停止服务后将文件移至受保护的备份位置，再重启并在本机创建账号。
- **仅在可信局域网开启共享。** HTTP 明文传输登录信息和 MCP 密钥。请直接使用服务器内网 IP，勿将端口映射到公网或通过本机代理转发外部请求。

## 运行配置

`TestPilot.Api/appsettings.json`还提供以下部署配置，修改后重启生效；省略时使用表内默认值。无效配置在启动时指出键名并拒绝启动。

| 配置项 | 默认值 | 含义与有效范围 |
|---|---|---|
| `OpenApiPath` | 未设置 | 新库默认不导入接口。显式指定 OpenAPI 文件可在默认项目首次初始化时导入一次。相对路径在源码运行时以仓库根目录为准，发布后以部署目录为准。 |
| `DefaultEnvironmentBaseUrl` | `http://localhost:8001` | 初始化及新建项目时“本机开发”环境的地址，含源码扫描新建的项目；须为HTTP/HTTPS地址，不含凭据、查询参数或片段。已有环境保持其页面设置。 |
| `Execution:RequestTimeoutSeconds` | `60` | 每次业务HTTP请求的超时秒数（响应头和正文读取），1–3600；不改变计划中整体轮询的超时设置。 |
| `Execution:MaxConcurrentTasks` | `4` | 全工作台同时运行的后台任务上限，1–64；批量执行的一批算一个任务，批内仍顺序执行。 |
| `Execution:HistoryRetentionCount` | `100` | 每个项目分别保留的计划完整报告、批次报告、后台任务记录数量，1–10000；在新记录写入时清理。运行中的任务暂不清理，完成后再收敛；每条计划的最近结果摘要独立保留。执行记录可分页浏览保留期内尚未清理的全部摘要。 |
| `Access:SessionHours` | `8` | 新登录会话有效小时数，1–168；调整后已有会话沿用原期限，可更换启动密码使其失效。 |
| `Access:LoginAttemptsPerMinute` | `5` | 每个客户端IP每分钟允许的登录尝试次数，1–1000；成功和失败均计数。 |

这些配置同样支持环境变量和直接运行DLL时的命令行覆盖。嵌套键在环境变量中使用双下划线，例如`Execution__RequestTimeoutSeconds=120`；命令行使用`--Execution:RequestTimeoutSeconds 120`。启动脚本另外支持`-OpenApiPath 'specs/custom.json'`临时覆盖文件路径。普通启动不读取内置示例文件。需要添加接口时，可在工作台扫描源码。

数据库提供程序由 `Database:Provider` 指定，未配置时使用 SQLite。`TESTPILOT_DATA_DIR` 下的 `data` 子目录用于保存附件和本地 SQLite 数据库。使用 MySQL 或 PostgreSQL 时需单独指定空库连接。

## 六个菜单

点击左侧菜单即可在顶部打开标签页，每个菜单只开一个。切换标签时保留搜索、滚动位置和当前表单。总览常驻，其他标签可点 × 或用鼠标中键关闭。关闭当前标签后回到左边相邻的页面。未保存的输入只在当前页面内保留，关闭标签、切换项目或刷新工作台前请先保存。

| 菜单 | 用途 |
|---|---|
| 总览 | 每条计划最新执行结果，按分类汇总，筛选失败/未执行并选择重跑 |
| APIs | 搜索和查看接口、请求参数及响应结构，支持单条、批量删除和清空接口目录 |
| AI计划 | 查看目的与步骤，填写必要参数、选择文件、选择环境、保存输入、执行测试 |
| 执行记录 | 查看逐步结果、响应和失败原因，导出HTML报告 |
| MCP | 管理本机和局域网连接，生成 Codex、Claude、Cursor 配置，查看 9 个工具 |
| 设置 | 项目名称和源码绑定、执行环境、服务地址、公共token/请求头与环境变量 |

总览、MCP、设置自动隐藏中间列表侧栏，让主内容占用可用宽度；APIs、AI计划、执行记录保留侧栏，切换菜单时自动恢复。桌面左侧菜单可折叠，顶部可切换项目、刷新、查看 MCP 状态和退出。手机上点击顶部列表图标打开目录。

AI 计划和执行记录默认只显示分类与数量。展开分类后每页显示 20 条摘要，点“加载更多”继续。“全部展开”会在各分类进入可视区域时加载首页，折叠后再次展开保留已加载的条目。点选条目才读取计划或报告详情。搜索和筛选覆盖当前项目全部保留记录，计划可按名称、分类和说明搜索。批量执行、集中准备输入仍按项目读取，不受侧栏加载进度影响。

执行记录按测试计划的业务分类分组，默认折叠，可全部展开或折叠。分类按最近执行时间排序，分类内按时间倒序；数量为当前搜索与筛选条件下的执行次数和失败次数。支持按计划名/分类名搜索、全部/失败/通过/已取消结果筛选，以及全部时间/今天/最近7天/最近30天筛选（按浏览器本地日历，含今天）。筛选无匹配记录时详情也显示空状态。新记录保存执行当时的分类、环境ID和名称，修改计划或环境不会改变历史详情及导出报告；未保存此信息的旧记录按当前关联计划分类，详情明确标注，计划已删除且无分类快照时归入“历史未分类”，环境显示“历史环境未记录”。批量执行产生的记录可打开“批次报告 · 测试覆盖度”。

AI计划侧栏点击“批量执行”，可按分类勾选或“全选已就绪”，统一确认后在后台顺序运行（每批1–100条）。使用各计划已保存的输入和环境；未就绪计划列出原因并禁止勾选，点击名称可补齐后重新检查。启动前整批预检，并核对项目、计划及环境版本；任一所选计划不满足条件时不发送业务请求。一条执行失败后继续其他独立计划，停止会取消当前请求且不再启动后续计划。进度面板汇总逐条结果并提供报告，收起或刷新后可在设置的“最近执行任务”中重新打开。批量执行不创建永久测试集，MCP仍只通过原工具执行单条计划。

接口目录按控制器名称分组并显示接口数。展开分组后按需读取，每页 20 条，点击“加载更多”继续。搜索覆盖所有页的名称、路径、说明和分组。进入接口页默认显示第一条，选中其他接口时单独查询详情。清理页的“全选筛选结果”包含尚未加载的匹配接口。APIs 和 AI计划默认全部折叠，搜索框下可点击“全部展开 / 全部折叠”；两页各自保留当前页面会话中的状态，刷新后恢复默认折叠。搜索时展开匹配分组，清空搜索后恢复原状态。扫描使用编译后的控制器元数据，不再以源码目录覆盖控制器名称。旧目录被归到“Controllers”或“根目录”时，入库时按标准 `/api/控制器/…` 路由恢复分组；旧自定义路由需重新扫描获取真实归属。

网页可准备生成任务描述、查看场景摘要、来源和待补项；语义生成和计划编排由已连接 MCP 的智能体完成。网页不提供扫描录入、接口说明编辑、内置AI服务、人工流程、测试集菜单和备份迁移。

“AI计划”和“执行记录”支持单条删除、勾选批量删除及清空当前项目，确认后操作。清理页沿用侧栏搜索，执行记录同时支持结果和时间筛选。可跨页勾选，“全选筛选结果”包括尚未加载的匹配项（单次最多 5000 条），更改筛选条件会清除勾选。删除计划保留历史报告，可单独删除无关联计划的生成记录，或在生成详情页删除本轮来源及关联计划。删除报告同步清理缓存和结果摘要，总览显示剩余历史的最近结果；清空执行记录后显示未执行。运行或排队中的计划受到保护，须先停止或等待任务完成。删除只作用于工作台本地资料。

“APIs”详情页可删除单个接口，侧栏“清理接口”可按搜索结果勾选批量删除或清空当前项目的全部接口。删除前确认，已保存计划保留接口及模型快照，执行报告保留；清空目录后重启不会自动恢复。重新扫描会导入源码中仍存在的接口。

## 当前自测结果

打开“总览”，每条当前计划只统计最近一次完整范围执行（按执行开始时间），不按历史执行次数累计。第一次失败、第二次通过显示通过；最新失败、取消或中断不会回退为旧通过。从未执行显示“未执行”，运行中的后台任务显示“执行中”。计划改名、改参数或修改说明不清除最近结果，已记录的计划或环境版本变化时显示提示。局部重跑单独保存，保留最近的完整范围结论。

顶部展示全部计划及通过、失败、执行中、取消、中断、未执行数量，列表按当前计划分类汇总。可按分类、状态和名称组合筛选，查看计划与最近报告。“当前未就绪”单独说明再次执行缺少的条件，不把它混成执行失败。过滤不改变整体统计分母。

可勾选列表中已就绪且未运行的计划，或点击“选择当前范围内失败项”，再“执行所选计划…”进入原批量执行页。该操作仅带入选择，仍会重新预检并确认后才执行；未就绪项目列出原因、不会自动运行。每批最多100条，运行中总览自动刷新，历史执行记录继续保留。

每条计划持久保存小型最近结果摘要，不额外保留整份报告。完整报告继续遵循现有历史数量限制，报告不再保留时总览仍有最近状态并显示“无保留报告”。升级前已裁剪且无法找到的历史结果不能恢复；旧数据基于仍保留的报告和执行任务汇总。

## 多组数据与批次覆盖率

1. 打开“AI计划 → 测试数据”，给共用步骤、角色和清理流程的场景添加数据组。填入验证目标和依据，按需覆盖公共参数或按步骤追加断言。差异值使用 JSON，删除覆盖恢复继承，`null` 留待补充，`""` 表示空字符串。公共文件按引用复用，凭据在执行环境中设置。
2. 集中准备输入时核对继承范围。每条计划最多 50 组、启用后合计最多 1,000 步。无组执行一次，全部停用或明确空选均会阻止执行。各组独立生成 `{{runKey}}`，提取值只在组内传递。失败后尝试本组清理并继续下一组，停止会取消后续清理。
3. 批量执行可以选择部分组。确认前核对目标、组数、步数和写入风险。执行记录中可查看各组预期与实际值，按当前版本单独重跑失败组。
4. 普通执行无需采集配置。采集模式要求本机管理员通过 `TESTPILOT_COVERAGE_PROFILE` 指定受控 .NET 实例配置。必须提供可验证的独占端口、探活标记和正常退出方式，并事先隔离数据库、存储、外部依赖及后台作业。工作台只对复制的产物插桩。覆盖率反映整个实例在采集期间的命中情况，无法分配给单个数据组。
5. 从批次报告查看接口、数据组、分支、行和方法统计，下载原始报告或比较同一条件的两批分支。详情过期后保留范围与摘要，受历史条数限制。新增的 `av_execution_scope` 表默认随启动创建。关闭 `Database:AutoCreateTables` 的已有 v5 库需先补建这一张表，MySQL 可单独使用[建表脚本](docs/设计文档/09-附件存储表结构.sql)的第 16 节。

[配置、复现命令、样例结果与中机试点前提](docs/TestPilot多组数据与覆盖率验收.md) · [MCP 数据组合约](docs/TestPilot-MCP详细使用文档.md)

## 智能回归与测试数据管理

- 总览可按 Git 工作区、单个提交或两个版本推荐回归计划，复核后进入批量预检。
- 总览和执行记录可比较结果。失败分析展示规则初筛与智能体回写的诊断。
- 前置创建步骤可声明保留、手动或自动清理策略。请在删除报告或修改环境前到总览的测试数据管理中处理待清理项。
- 通过 AI 计划生成带来源的功能测试点，在总览查看断言证据。采集后可预览补测变更，确认后追加计划或数据组，复跑检查实际增量。

[使用说明、MCP 示例、存储与验证范围](docs/TestPilot智能回归与测试数据管理.md)

## 集中准备执行输入

在“AI计划”侧栏点击“集中准备输入”，可按分类查看就绪情况，筛选未就绪项，在同一页填写各计划的参数、选择文件或调整执行环境。支持保存单条计划，或将修改的1–50条计划一起保存并重新检查；保存不发送业务请求。完成后点击“去批量执行”继续使用已有执行入口。

- 公共 token 继续从各计划选择的环境继承，不要求逐计划重复填写，也不复制到参数中。切换环境后，保存时重新校验认证和执行条件。
- “复用此输入到指定计划”要求逐个勾选目标计划，并明确选择接收参数；只提供类型和可选值兼容的目标，不按同名自动应用，也不自动替换已继承的认证参数。应用后仍需保存并检查。
- 保留数字、布尔、对象等输入类型；缺失值可留空保存，执行仍被阻止。业务规则待确认和无法自动覆盖的场景单独展示，不能靠填参数消除这些缺口。
- 已保存的文件只显示文件名，未修改就保留原内容；跨计划复用文件前需重新选择文件。单文件50MB，一次集中保存请求合计100MB（含各目标参数的Base64内容）；超出时按计划分次保存。
- 多条输入同一事务保存：任何计划校验失败、计划版本过期或环境配置变化，整批都不会写入，页面保留草稿并提示重新读取。集中保存还会校验当前项目，防止项目切换后误写。

集中页只修改已声明参数及执行环境，不编辑步骤和断言；仍沿用现有智能体维护计划的流程。集中查询不返回文件Base64或环境凭据，原有单计划准备入口保持兼容。

## 开发自测与已有用例自动化

AI计划侧栏点击“准备生成计划”，选择方式、填写简短目标和资料位置，生成任务描述并交给当前智能体。智能体使用自身模型，无需再配置AI服务。

- **开发自测**：不要求正式测例。根据目标、需求/设计、相关源码及本次变更推导场景，生成完整的准备→业务调用→验证→清理计划。
- **已有用例自动化**：读取测试团队维护的文件或平台用例，保留编号、版本和原文依据，结合源码编排执行步骤，不另建正式用例库。Word/PDF/Excel和外部平台由智能体自身能力读取；工作台直接读取的测例文件仍限文本格式。
- 需求、设计和明确契约优先于实现。只有源码时明确标注“当前实现”依据及业务正确性局限；未知业务预期可以保存，但列入待确认并阻止执行。
- 每条新生成计划显示场景、前置条件、关键业务操作、预期和依据。复杂业务顺序保留在摘要中，具体接口编排仍由智能体维护；用户可要求智能体按原ID修改。
- “生成记录与待补项”保留处理范围、资料来源及未自动覆盖项。仅有缺口、没有可执行计划时也可保存，重新打开仍可查。记录不代表已执行、已通过或完整覆盖。

示例：“订单取消功能刚开发完成，没有正式用例。根据需求和本次变更生成开发自测计划，覆盖主流程、状态限制、权限和重复操作，先保存不要执行。”

`get_plan_context`新增`generation_mode=auto/selfTest/testCases`、`reference_material`、`changes`及`generation_id`；auto在提供测例时选择已有用例模式，否则选择开发自测。`save_plans`新增`generation`（模式、目标、范围、来源、缺口），计划新增`design`摘要与`generationId`关联。仅有缺口时允许`plans=[]`。新一轮生成同时提交记录和计划，更新旧计划保持兼容；原子保存、项目隔离及版本检查继续生效。客户端需重新连接以刷新工具schema。

## 智能体工作流

1. 设置项目源码位置与执行环境，在MCP页启用并将配置交给智能体客户端。
2. 告诉智能体源码、需求文档和设计文档位置，以及简短测试目标。Word/PDF等由智能体自身的文件能力阅读，不由工作台直接解析。
3. 智能体扫描接口并确认应用变更，根据源码补充说明，读取计划上下文并创建或修改计划。
4. 网页刷新，在AI计划中核对步骤、补充真实输入或文件，点击执行。
5. 查看进度，必要时停止；在执行记录查看及导出HTML报告。也可明确让智能体执行和分析结果。

例：“扫描D:\Project，根据需求及设计文档生成上传→创建→查询→清理的冒烟计划，真实账号和文件留待补充，先保存不要执行。”

## 多人使用和项目选择

每个浏览器标签页用 `sessionStorage` 保存所选的项目 ID。首次打开工作台时使用默认项目。新建、切换项目和应用扫描结果不会改变其他页面的选择。原项目被删除时，读写请求会失败。刷新工作台后会明确提示并打开可用项目。

网页客户端通过 `GET projects` 获取项目列表，用 `GET workspace?compact=true&projectId=...` 打开工作区。项目相关读写均需带 `projectId`，原 `PUT projects/{id}/activate` 已移除。后台任务的查询、停止和报告下载也要带启动时的项目 ID。编辑名称和源码绑定时提交项目列表中的 `revision`。计划和环境版本与项目绑定，发生冲突时重新读取并核对修改。

工作台仍使用共享账号和 MCP 密钥。持有访问权限的成员可选择任何项目，同一项目的修改对所有人可见。请仅向可信团队开放。

## 九个 MCP 工具

先调用 `testpilot_list_projects`，根据名称和源码路径确认目标，将返回的 `projectId` 作为后续调用的 `project_id`。按源码路径发现项目时可以直接扫描，应用后从结果中选择具体项目 ID。网页切换项目不会改变 MCP 的操作目标。

| 工具 | 作用及操作 |
|---|---|
| `testpilot_list_projects` | 查询项目 ID、名称、源码路径和接口、计划数量 |
| `testpilot_scan_apis` | 预览时传 `project_id` 使用项目绑定，或传 `source_path` 发现项目。应用时传 `preview_id` 复用已核对的目标 |
| `testpilot_get_apis` | 按keyword/group搜索，offset/limit分页；有api_id返回详情 |
| `testpilot_complete_descriptions` | `action=context`先从源码更新响应结构、展开data，再取全项目清单或指定api_id的缺失字段；`action=save`提交project_id/api_id/revision/items |
| `testpilot_get_plan_context` | 列计划和环境；plan_id读计划；goal或include_source=true读取设计源码。返回projectId/revision |
| `testpilot_save_plans` | project_id/revision/plans原子保存；无id创建，有id更新；adopt_latest_apis=true表示已复查并采用最新接口 |
| `testpilot_validate_plan` | 传入 plan_id，返回就绪结果、目标地址、projectId 和本次执行专用的 revision |
| `testpilot_execute_plan` | 确认目标后传入 plan_id、project_id 和校验返回的 revision，启动后台执行并返回 executionId |
| `testpilot_execution` | `action=get`按execution_id查进度及报告，或run_id查历史；`action=stop`停止任务。支持历史、版本对比、失败诊断、变更影响、资源、测试点和补测线索 |

升级后请重新连接 MCP 客户端以刷新工具定义。保存和预览不会执行测试，执行须明确触发。

说明补充流程为context清单→逐接口context→智能体分析→save→汇总added；返回清单不等于完成。源码片段证据验证不保证语义正确，需核验。

字段注释仅含 `<see cref="…"/>` 时，扫描会读取引用目标的真实说明；未解析的类名/属性引用不作为有效说明。已有目录加载时会清理这类占位文字，原引用保留为来源元数据；重新扫描或智能体补充后显示有效说明，证据不足显示“暂无说明”。实际说明、示例及计划快照不作此类替换。

响应 `data` 声明为 `object` 时，源码扫描会沿 `Result.Success(...)` 等包装方法的实参追踪具体结构，包括多层转发、命名参数、局部变量、泛型及异步业务方法。每个接口独立展开字段、嵌套对象和列表，多个返回结构以分支保留，并记录代码来源；运行时动态创建等无法静态确认的结构仍保留未知，递归或部分路径无法解析时标注覆盖不完整。更新扫描器后须重新扫描并应用预览，已有目录才会获得这些结构。

## 计划及执行规则

- 执行前调用 `testpilot_validate_plan`，核对项目、计划、环境和地址。把返回的 `projectId` 作为 `project_id`，连同 `plan_id` 和本次 `revision` 提交给 `testpilot_execute_plan`。计划编辑版本不能代替执行版本。项目或配置变化后须重新校验并确认。
- 请求体标为必填时，普通步骤必须提供非 null 的 `input.body`。缺失字段与 JSON `null` 分开判断。同一步先用入步变量完成断言，再发布提取值。轮询只发布达到目标状态的最后一次响应值，必需提取缺失会使步骤失败。
- `persistencePending` 表示报告尚未写入完成。临时文件占用时服务会重试保存，期间保持任务可查询，避免重复发送请求。等待标志清除再打开报告。运行、排队或等待保存期间不能删除对应项目。
- 网页用 `workspace?compact=true` 读取工作区，接口、计划和报告列表留空，保留公共模型。兼容接口 `workspace` 仍提供完整接口目录、计划和最近 50 条报告摘要。
- `directory?projectId=…&kind=plans&mode=groups` 返回分类统计。`kind=apis` 查询接口，`kind=runs` 查询执行记录。接口详情使用 `kind=apis&mode=detail&apiId=…`，省略 `apiId` 时读取首条。`mode=page` 可传 `category` 和从 0 起的 `offset` 查询 20 条摘要，`mode=ids` 返回匹配的 ID 供全选。完整计划和报告按 `plans/{id}/preparation`、`runs/{id}` 加载。保存环境时调用 `PUT environments/{id}?projectId=…&revision=…`，两项来自 `workspace.projectId` 和 `workspace.environmentRevision`。冲突返回 HTTP 409。


- 一条计划一个场景。同组前序提取变量供后续步骤使用，不同计划隔离；名称和中文说明不控制变量范围。
- 用parameters声明真实输入，null待补；input和断言expected支持{{变量}}。数字/布尔/对象保留JSON类型。创建接口能提供的ID仍由extract获取，不手填替代流程。
- 旧计划中仅用于认证请求头的null参数可自动继承环境同名公共头，网页显示“无需重复填写”，继承值不写回参数。单独填写的token优先；明确空字符串/失效值及业务输入不替换。环境未配置或参数还用于正文/断言时仍须补值。
- 多角色计划在“设置→执行环境→角色token”按角色名称录入一次凭据，本环境所有计划共用。默认使用`token`请求头，也可配置`Authorization`及`Bearer `前缀或自定义认证头。角色 token 明文保存到数据库，生成上下文仅提供角色元数据。
- AI选错角色时，可在“AI计划→执行步骤”展开对应步骤，在“执行角色”下拉框中更正，再点击“保存输入”。可选择当前环境中的角色、未登录或默认认证；保存只更新所选角色并重新检查，不发送业务请求。修改已持久保存，后续执行使用新的角色token。环境或计划在编辑期间变化时拒绝覆盖，刷新后重新选择。显式认证输入与角色绑定冲突时会提示由智能体整理原认证输入。
- 智能体根据需求、测例和鉴权源码，为每步填写`authRole`（如`管理员`、`普通用户A`）；执行时自动取所选环境的对应token，准备/业务/验证/清理可分别使用不同角色，越权测试保留预期被拒绝的身份。缺角色或token可保存计划，整条计划在发送请求前阻止执行并提示到设置补充。角色语义不明时须确认，不能按接口权限自动升级身份。切换环境或更新token后自动重新绑定，不需要逐计划填写token。
- `authRole="anonymous"`明确不发送环境认证；选择角色时会排除其他公共认证头，并禁止同时手填认证头/auth/cookies。登录提取凭据、故意失效token等场景仍可使用显式输入，留空`authRole`。旧计划继续沿用原认证方式，需让智能体按原ID维护步骤后才能使用角色绑定，不根据名称自动猜测迁移。客户端需重新连接以刷新MCP步骤schema。
- 每步用apiId指定已导入接口；结构化input、extract、assertions由智能体维护，网页只读。网页可单独修改步骤执行角色，保存输入有版本校验，不会改变接口、业务输入结构或断言。
- 失败跳过后续依赖步骤，alwaysRun清理仍尝试；取消后不再发送后续或清理请求，已发生副作用不回滚。
- GET支持有界轮询；GET 下载可检查元数据和 CSV、XLSX、ZIP 内容，最多读取2MB，不代表文件业务或CAD几何正确。
- 单文件最多50MB，页面选择的附件按原始字节保存到 `data/objects/<项目内部ID>/upload` 目录，运行时还原字节通过multipart发送，不读取任意磁盘路径。文件变化后须重新选择。
- 旧版无版本号的数据行须预览并确认转换才能运行。人工步骤、多场景混排及脚本仍无法执行。不要省略人工验证再声称流程完整；无法自动完成的测试在智能体汇总为待补项。
- 接口更新影响计划时标记复查；智能体核对后用save_plans及adopt_latest_apis更新。保存时项目或计划版本变化则拒绝覆盖。

## 数据与边界

数据库实体、连接和建表入口位于 [TestPilot.Database](TestPilot.Database/TestPilotDatabase.cs)。全新部署使用空库，已有 JSON 文件不会导入。项目页可查看附件位置。

| 配置 | 默认值 | 用途 |
|---|---|---|
| `Database:Provider` | Sqlite | 也可选 MySql、PostgreSql |
| `Database:ConnectionString` | SQLite 使用 data/apiverify.db | 其他数据库需先创建空库，使用环境变量 `Database__ConnectionString` 提供连接信息 |
| `Database:AutoCreateTables` | true | 启动时通过 SqlSugar Code First 创建缺失的表、主键和索引。已有表单独升级 |
| `Database:PassedDetailDays` / `FailedDetailDays` | 7 / 30 | 成功和其他报告详情保留天数 |
| `Database:DetailQuotaMiB` / `SummaryDays` | 2048 / 180 | 每项目报告详情预算和报告摘要保留天数，另受执行历史条数限制 |

仅初始化表结构可运行 `dotnet run --project TestPilot.Api/TestPilot.Api.csproj --no-launch-profile -- --init-database`。配置为 false 时仅检查所需表。MySQL 如需设计稿中的物理外键、检查约束和排序规则，可在空库先执行 [MySQL 脚本](docs/设计文档/09-附件存储表结构.sql) 并关闭自动建表。通用建表模式的引用完整性由应用维护。

表结构 v5 用于空库初始化，不自动迁移旧版本。接口目录使用自增主键 `av_api.id`，`api_id` 保留完整接口标识。计划通过同一项目下的 `av_plan_api.api_row_id` 关联接口。接口定义和说明见 `av_api.spec_json`，公共模型和最近扫描差异见 `av_project.schemas_json` 和 `scan_json`。

业务表的 `*_file` 字段直接保存相对于 `data/` 的路径。例如查询 `SELECT project_id, name, plan_file FROM av_plan` 后，将 `plan_file` 拼到服务端 `data/` 目录即可打开计划。计划、快照、模型、生成记录、预检错误和报告详情保存为 UTF-8 JSON。上传文件以原始字节保存，使用原扩展名的小写形式，无有效扩展名时用 `.bin`。同项目内按内容和扩展名去重。附件表使用自增数字主键 `attachment_id`，`storage_key` 直接记录相对路径。校验摘要 `content_hash` 和去重摘要 `dedup_hash` 使用 64 位十六进制文本，独占文件的去重摘要为空。读取时校验 SHA-256，请通过工作台修改数据。

环境请求头和变量分别保存在 `av_environment.headers_json` 和 `variables_json`，角色令牌保存在 `av_role_credential.token`。**数据库、附件和 MCP 密钥均为明文**，请限制数据目录、数据库和备份的访问权限。备份时停写并同时保存数据库和 `data/`。工作台密码仍保存单向哈希。登录会话仅保存在单个服务实例的内存里，浏览器只保存随机会话号，服务重启后需重新登录。报告到期后仅返回摘要，写入时回收过期或超额文件。

本机和局域网均需登录后使用工作台页面和业务管理 API。启用 MCP 后，本机进程可直接调用，其他局域网设备须提供 MCP 密钥。业务服务仍自行验证身份与权限。源码扫描执行目标项目 `dotnet build --no-restore`，可能运行其自定义构建步骤。静态扫描可能遗漏 Minimal API、动态注册、外部控制器等。

启动脚本按源码、配置和静态资源内容选择 `bin/runtime` 下的构建目录。相同输入复用目录，源码变更会生成新的目录。旧目录可能被 MCP 配置引用，脚本不会清除历史版本。

## 当前回归

```powershell
dotnet run --project tests/AiContract/AiContract.csproj
python tests/response-data-inference.py
dotnet build TestPilot.Api/TestPilot.Api.csproj -p:BuildWeb=true -o test-output/simple-build
$env:TESTPILOT_HOST_DLL = (Resolve-Path 'test-output/simple-build/TestPilot.Api.dll').Path

python tests/scan-regression.py
python tests/description-schema-mcp.py
# PLAYWRIGHT_PATH可指定已有Playwright模块
node tests/simple-workbench.cjs
# 90 条计划及 90 条记录的隔离分页回归
node tests/directory-workbench.cjs
# 双标签页、项目隔离、MCP 并发保存与版本冲突
node tests/api-directory.cjs
powershell -NoProfile -File tests/startup-regression.ps1
# 运行配置验证：使用独立配置/数据目录和本机HTTP夹具
# 可通过TESTPILOT_HOST_DLL指定上面构建的DLL
node tests/runtime-configuration.cjs
# LAN验证需本机有私有IPv4网卡，使用独立数据目录和动态端口
node tests/lan-access.cjs
```

simple-workbench使用独立数据目录、动态本机端口和临时Web项目，验证扫描、9工具契约、说明补充、计划新建/更新、并发保护、文件上传、6菜单、执行/停止/报告。结果见test-output/simple-result.json。没有调用真实业务服务或真实AI提供商。

旧版integration.cjs/features.cjs及tests/legacy保留历史参考，其工具/界面断言不适用于当前收缩版本。当前有效回归为上述命令。

文件上限：50MB指50,000,000字节。网页保存输入的总请求上限为100MB（包括Base64和其他参数）；多个文件合计可能先达到总上限。大文件仍通过网页选择并保存内容，MCP单消息继续限制2MB，智能体生成文件参数后由网页选择文件。附件在内存中编码，落盘时保存原始字节，选择/保存大文件会增加耗时，业务服务本身也必须允许对应大小。
