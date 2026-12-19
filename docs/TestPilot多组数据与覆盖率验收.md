# TestPilot 多组数据与覆盖率验收

2026-12-18 在 Windows 本机完成隔离验证。对应[下一阶段开发计划](TestPilot下一阶段开发计划.md)。多组数据可对普通 HTTP 环境独立使用。覆盖率目前只支持受控的本机 .NET 测试实例。中机试点仍待隔离条件就绪。

## 开发人员操作

1. 在 AI 计划的“测试数据”添加组，给组名、目标和依据填入可核对的业务含义。使用“覆盖”填写差异 JSON，使用“恢复继承”跟随公共输入。步骤下的追加断言与公共断言共同执行。集中准备可检查哪些组会继承公共参数的改动。
2. 打开批量执行，选择计划和启用组，核对环境、组数、步骤及写入风险后启动。轮询可使请求数超过步骤数。停止后不再发后续业务或清理请求，应检查已发生的写入。
3. 从执行记录按组查看断言路径、预期、实际和跳过原因。修改计划并保存后，可用原报告的失败组 ID 重新预检，按当前计划版本普通执行。总览只采用完整范围的执行，失败、取消和中断都有独立状态。
4. 采集时在批量执行选择“采集代码覆盖率”。从进度或执行记录打开“批次报告 · 测试覆盖度”，按程序集、类、方法和文件展开。若源码超出允许目录、缺失或校验值不一致，页面仅显示位置与原因。报告附件包含原始 JSON、源文件路径和匹配的源码行，应按项目资料管理访问权限。
5. 用报告中的补测任务说明让已连接的智能体核对源码、需求与用例，先列新增、修改、重复项和副作用，复核后保存。复跑用同一构建、采集规则、环境与数据基线。选择基线批次比较新增、丢失和仍未命中的位置。环境版本按项目环境配置计算，其他环境的修改也可能暂停比较。

[九个 MCP 工具与数据组参数](TestPilot-MCP详细使用文档.md)覆盖生成上下文、保存、选择、校验、执行和分页查询。此次验证了 MCP 契约和网页任务说明，未连接外部模型。补测样例由固定夹具构造。

## 受控实例配置

先在宿主机设置环境变量 `TESTPILOT_COVERAGE_PROFILE` 指向可信管理员维护的 JSON 文件，启动工作台后使用配置中相同的项目 ID、环境 ID 和地址。未设置或检查失败时仍可普通执行。下面是无数据库样例的配置格式，实际绝对路径、空闲端口和源码版本由复现脚本生成。

```json
{
  "projectId": "local",
  "environmentId": "sample",
  "baseUrl": "http://127.0.0.1:65474",
  "directory": "F:/isolated/sample/original",
  "entry": "CoverageSample.dll",
  "modules": ["CoverageSample.dll"],
  "tool": "F:/AI/ApiPilotHost/test-output/collector/coverlet.exe",
  "sourceRoot": "F:/AI/ApiPilotHost/tests/CoverageSample",
  "sourceRevision": "c9a81b2266a33813c350bc2aba24db4650bad4ae6d608759439c7b6e4f0c9577",
  "dataBaseline": "no-database",
  "readyPath": "/ready",
  "stopPath": "/stop",
  "isolatedDatabase": true,
  "isolatedStorage": true,
  "backgroundJobsDisabled": true,
  "externalServicesIsolated": true
}
```

- `directory` 应为独立、可直接运行的构建产物目录。工具使用 `dotnet` 启动入口副本，服务需遵守 `ASPNETCORE_URLS` 的本机独占地址。目标模块明确列出业务 DLL，各自须有匹配的 portable PDB。确认后再次核对构建指纹。工作台不会重新编译或向业务工程安装依赖。
- 此实现要求实例支持 GET 探活并原样返回环境变量 `TESTPILOT_INSTANCE`，同时支持 POST 正常退出。标记用于识别本批实例。样例通过 `StopApplication()` 正常退出。禁止把此类测试端点开放给外部网络。仅有业务 URL 的服务可使用普通执行。
- 四个隔离开关是管理员核实后的声明。副本仍会继承进程环境，数据库连接、队列、存储及第三方调用须由宿主机保证隔离。使用独立测试账号和数据，确保没有其他流量。工作台不会自动清空数据库或停止系统上已有的服务。
- 采集状态与业务结果独立。普通执行显示未采集，启动、退出或解析失败显示采集不完整。缺失或不匹配的符号可在预检阶段直接阻止启动。批次原始报告及解析行保存在项目附件中，详情过期后保留统计摘要直至历史裁剪。运行、批次关联、组状态和重启检查点由新增的 `av_execution_scope` 保存。重启只恢复最近一次开始组时的摘要，未完成请求需要人工核对。

## 本机实测与复现

测试采用 .NET SDK 10.0.400、Debug 构建、portable PDB、Coverlet.Console 10.1.1，命令行版本为 `10.1.1.1+a84a5a9ab1`。统计规则为 `[CoverageSample]*`，数据基线为 `no-database`。样例见 [Program.cs](../tests/CoverageSample/Program.cs)。

| 检查 | 观察结果 |
|---|---|
| 多组普通执行 | 三次查询依次通过、失败、通过。第二组预期 43，实际 42。修正后仅重跑第二组，请求总数由 3 变 4，总览保留全量失败。最后全部重跑并通过，总请求数 7 |
| 独立采集第一轮 | 两次输入 1，两次返回 standard，Query 分支命中次数为 0 和 2，覆盖 1/2 |
| 独立采集第二轮 | 输入 1 和 2，依次返回 standard 和 custom，命中次数为 1 和 1，覆盖 2/2 |
| 无插桩对照 | 两个响应与第二轮一致。该轮采集含启动和退出约 2750 ms，对照约 2696 ms，单轮多约 55 ms。仅请求阶段分别约 38 和 21 ms，单次测量不用于性能承诺 |
| 工作台批次 | 第一批仅 d1，第二批 d1 和 d2。两次均从数据库重新读取报告。Query 从 1/2 到 2/2，整个程序集从 2/6 到 3/6，后者为 50%。两批均调用并通过 1 个不同接口 |
| 异常与回收 | 端口已占用、缺 PDB、强制退出和损坏 JSON 留有异常记录。另测拒绝错误 PDB 与后台任务未关闭的配置。正常退出后端口释放，原始文件清单及 SHA-256 一致 |
| 汇总和恢复 | 模拟两个模块命中 1/2 和 9/10，合计 10/12。契约覆盖凭据脱敏、断言冲突、角色、组内清理、取消、重启、局部历史及详情过期 |

**补测变更**　保留 d1 的 HTTP 200 和 `$.result == "standard"`，纳入 d2 的 `library=2`，追加 `$.result == "custom"`。实际新增 1 条 Query 分支，丢失 0 条，仍未命中 3 条。两条在未被任何 HTTP 路由调用的 Uncalled，另一条来自启动代码中实例标记缺失时的回退。探活使用标记，不能为计数移除它。分支统计覆盖实例的整个生命周期，含启动、探活与退出，不能推定单组归属。

运行以下 PowerShell 命令前按 README 准备开发环境。本机浏览器使用 Edge，采集脚本使用 Python 3。仅在首次缺少工具时安装本地依赖。

```powershell
.\scripts\Build-TestPilot.ps1 -Test
dotnet build TestPilot.Api/TestPilot.Api.csproj -p:BuildWeb=true -o test-output/simple-build --no-restore
dotnet tool install coverlet.console --tool-path test-output/collector --version 10.1.1
npm install --prefix test-output/browser playwright --no-audit --no-fund
$env:TESTPILOT_HOST_DLL = (Resolve-Path test-output/simple-build/TestPilot.Api.dll).Path
$env:PLAYWRIGHT_PATH = (Resolve-Path test-output/browser/node_modules/playwright).Path
node tests/element-controls.cjs
node tests/simple-workbench.cjs
python -X utf8 tests/coverage-probe.py > test-output/probe.log
if ($LASTEXITCODE -ne 0) { throw "采集验证失败" }
node tests/coverage-workbench.cjs (Get-Content test-output/probe.log -First 1)
```

脚本每次在 `test-output` 下新建独立目录。此次采集目录为 `coverage-_g10u23i`。查阅 `summary.json`、`before.json`、`after.json`、`first/raw.json`、`second/raw.json`、`batch-1.json`、`batch-2.json` 和 `coverage-ui.png`。浏览器结果另存为 `test-output/simple-result.json`。这些本机产物不纳入版本控制。

## 中机试点尚待验证

核对本机 ZhongJi 仓库 `b946b9d`。Admin 的 `Program.cs` 使用 ListenAnyIP，启动 PDF 提取和文件清理作业，并涉及 OCR、数据库与 MinIO。当前没有核实专用数据基线、后台任务禁用、外部依赖隔离和实例生命周期控制，未启动业务服务，也未发送中机读写请求。

建议首条只读候选为 `POST /api/Category/GetCategoryList`。依据为 `Controllers/CategoryController.cs` 的表单和授权过滤器、`GetCategoryListRequest` 及 `Components/CategoryOper.cs` 的名称筛选。先核对同一角色在材料基本性能库（`lib_type=1`）可见的分类编码。首轮不填 `searchName`，第二轮增加一个已核对且能区分记录的关键词，校验返回树中的 `code`、`type` 和 `child`。标准库相关逻辑使用 3，需核对数据后再纳入。正式预期、分类编码与关键词仍待确认。只读样例通过后才开展创建、查询、验证和全批次试点。
