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

扫描器在独立输出目录编译项目，只加载 ASP.NET Core 控制器、API Explorer 和 XML 注释，不执行原业务程序入口、控制器动作、数据库初始化或后台任务。绑定源码项目后，由 MCP 工具 `apipilot_scan_current_openapi` 触发扫描，并按控制器源码所在目录分组接口；不会调用 AI。页面的「同步项目文档」只重新加载现有 OpenAPI 文件。其他项目可通过「导入 OpenAPI」导入 OpenAPI 3 JSON。

## 三个核心能力

### APIs

- 左侧「接口目录」旁的「清空接口」会在确认后删除当前项目的接口、备注、标签及模型。保留环境、执行计划及其接口快照、执行记录；重启后仍为空，可再导入文档或通过 MCP 扫描。
- 分组、搜索、参数、请求 schema、响应定义。
- 补充业务备注和标签，供 AI 理解前提条件与字段语义。
- 按 HTTP 方法 + 路径更新，保留备注和标签；导入其他文档时保留已有接口。
- 保存计划时将每一步引用的接口复制为快照；API 后续同步不会更改已存计划行为。编辑计划时仅新增步骤会获取当前 API 定义，旧步骤保留各自快照。
- OpenAPI 不包含的方法内部隐式字段，仍需在文档或业务备注中补充。扫描器会保留已有文档中核验过的表单、响应及认证补充。

### AI 执行计划

1. 在「环境配置」设置服务地址、默认请求头和变量。
2. 在「设置」填写 OpenAI-compatible HTTPS 基础地址（例如 `https://api.example.com/v1`）、模型和 API key。
3. 在「AI 计划」描述业务目标，选择相关接口并生成。
4. 检查步骤、请求输入、响应提取和断言，保存后点击「保存并执行」。

也可完全手工创建计划，或通过 MCP 让外部 AI 编排，无需配置内置模型密钥。

输入支持 `query`、`path`、`headers`、`cookies`、`body`、`auth`。用 `{{变量名}}` 引用环境或前序步骤提取的值。示例：

```json
{
  "input": {"headers": {"loginToken": "{{loginToken}}"}},
  "extract": [{"name": "resourceId", "jsonPath": "$.data.items[0].id"}],
  "assertions": [{"kind": "jsonPath", "path": "$.status.code", "operator": "equals", "expected": 1, "message": "业务成功"}]
}
```

支持 JSON 点路径及数组索引，断言类型有 `httpStatus`、`jsonPath`、`contains`；操作符有 `equals`、`notEquals`、`exists`、`contains`、`greaterThan`。步骤顺序执行，HTTP 错误或断言失败即停止。运行报告显示响应、耗时、断言和提取变量，可导出 JSON。

### MCP

在「MCP」点击「启用并生成配置」，选择 Codex / Claude Desktop / Cursor 格式并复制。配置使用独立 exe 的 `--mcp-stdio` 桥接，工作台 HTTP 服务需保持运行。复制后的配置包含访问密钥；重新签发会撤销旧密钥。

提供 10 个工具：

| 工具 | 用途 |
|---|---|
| `apipilot_scan_current_openapi` | 从当前文档更新接口 |
| `apipilot_list_apis` | 搜索接口 |
| `apipilot_get_api_detail` | 读取接口定义 |
| `apipilot_list_environments` | 读取环境名称及变量名 |
| `apipilot_list_plans` | 列出计划 |
| `apipilot_get_plan` | 读取计划 |
| `apipilot_create_plan` | 创建并校验计划 |
| `apipilot_validate_plan` | 再次校验计划 |
| `apipilot_execute_plan` | 显式执行已保存计划 |
| `apipilot_get_run_result` | 查询脱敏报告 |

## 本地数据与边界

- 默认数据：`%LOCALAPPDATA%\FarmPaperlessSercvice\ApiPilot`。`APIPILOT_DATA_DIR` 可覆盖目录。
- 工作区使用 Data Protection 加密，Windows 上再用当前用户 DPAPI 保护加密密钥。
- 仅监听 loopback；拒绝外部 Origin；MCP 另需 Bearer token。
- 本工具不会改变 APIPost 或业务服务的 License。实际请求业务接口时，原服务自己的登录、权限与许可校验仍有效。
- AI 生成时会向配置的模型服务发送所选接口文档、业务备注和需求；不发送环境变量值。
- 当前是顺序计划 MVP，支持 JSON、文本、URL 编码表单及文本 multipart 字段；尚不支持磁盘文件上传、循环、条件分支、并行编排和完整 JSON Schema 标准校验。兼容保存 `preScript`/`postScript` 字段，但不会执行任意 JavaScript；MCP 创建计划拒绝脚本字段，跨步骤数据应使用确定性的 `Extract` 和 `{{变量}}`。
- 创建项目时可填写源码根目录或项目目录；MCP 的 `apipilot_scan_current_openapi` 会运行隔离扫描器，按控制器源码所在目录分组并更新该项目接口库。扫描器仅读取源码和程序集元数据，不启动业务服务、访问数据库或调用 AI。
- 导入按方法和路径合并，schema 按名称合并；不同系统出现相同路由或同名模型时，应使用独立数据目录。

## 发布与验证

```powershell
dotnet publish .\ApiPilotHost.csproj -c Release -o .\publish
dotnet run --project .\tests\AiContract\AiContract.csproj
# 浏览器测试需要 Playwright；PLAYWRIGHT_PATH 可指定已安装模块的绝对路径。
node .\tests\integration.cjs
```

发布目录的 `ApiPilotHost.exe` 可单独启动，需 ASP.NET Core 10 runtime。从发布目录启动后访问上面的本机地址。

APIPost 逻辑调查记录位于 [docs/api/apipost-ai-flow-mcp-analysis.md](../docs/api/apipost-ai-flow-mcp-analysis.md)。本实现参考其 MCP 项目授权、独立流程步骤快照、串行执行和运行摘要/详情分离模型；APIPost JavaScript 前后置脚本属于对方代码执行能力，目前不在执行器范围内。

已验证：接口导入/保留备注、schema 引用与变量校验、保存后快照隔离、顺序执行、数组提取、断言、失败停止、敏感字段遮盖、MCP 认证/只读工具/文档同步/stdio，以及五个界面与环境弹窗。AI 通过替身 HTTP handler 验证请求地址、密钥隔离、计划保存及拒绝虚构接口。**未调用真实模型提供商，也未发送真实业务请求。**
