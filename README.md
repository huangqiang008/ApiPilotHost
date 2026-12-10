# ApiVerify 本地API测试工作台

当前范围：网页查看和执行，智能体通过MCP准备和维护接口与测试计划。当前智能体直接使用自身模型，不需要为工作台另配AI服务。

## 启动

需要.NET 10 SDK，在仓库目录执行：

```powershell
powershell -NoProfile -File .\Start-ApiVerify.ps1
```

打开 http://127.0.0.1:17881 。页面顶部可切换项目和刷新智能体保存的内容。

## 六个菜单

| 菜单 | 用途 |
|---|---|
| 总览 | 当前项目接口数、计划数、当前版本的最近结果及待处理事项 |
| APIs | 搜索和查看接口、请求参数及响应结构，只读 |
| AI计划 | 查看目的与步骤，填写必要参数、选择文件、选择环境、保存输入、执行测试 |
| 执行记录 | 查看逐步结果、响应和失败原因，导出HTML报告 |
| MCP | 启用本机连接，生成Codex/Claude/Cursor配置，查看8个工具 |
| 设置 | 项目名称和源码绑定、执行环境、服务地址、公共token/请求头与环境变量 |

网页不提供扫描录入、接口说明编辑、计划生成与编排、内置AI服务、数据驱动表格、人工流程、测试集菜单、备份迁移和报告对比。扫描和计划维护全部交给智能体。

## 智能体工作流

1. 设置项目源码位置与执行环境，在MCP页启用并将配置交给智能体客户端。
2. 告诉智能体源码、需求文档和设计文档位置，以及简短测试目标。Word/PDF等由智能体自身的文件能力阅读，不由工作台直接解析。
3. 智能体扫描接口并确认应用变更，根据源码补充说明，读取计划上下文并创建或修改计划。
4. 网页刷新，在AI计划中核对步骤、补充真实输入或文件，点击执行。
5. 查看进度，必要时停止；在执行记录查看及导出HTML报告。也可明确让智能体执行和分析结果。

例：“扫描D:\Project，根据需求及设计文档生成上传→创建→查询→清理的冒烟计划，真实账号和文件留待补充，先保存不要执行。”

## 八个MCP工具

| 工具 | 作用及操作 |
|---|---|
| `apiverify_scan_apis` | `action=preview`扫描并返回预览；`action=apply`提交preview_id应用。支持source_path，省略用项目绑定 |
| `apiverify_get_apis` | 按keyword/group搜索，offset/limit分页；有api_id返回详情 |
| `apiverify_complete_descriptions` | `action=context`取全项目清单，指定api_id取源码及缺失字段；`action=save`提交project_id/api_id/revision/items |
| `apiverify_get_plan_context` | 列计划和环境；plan_id读计划；goal或include_source=true读取设计源码。返回projectId/revision |
| `apiverify_save_plans` | project_id/revision/plans原子保存；无id创建，有id更新；adopt_latest_apis=true表示已复查并采用最新接口 |
| `apiverify_validate_plan` | plan_id检查执行就绪，不发送请求 |
| `apiverify_execute_plan` | plan_id明确启动后台执行，返回executionId |
| `apiverify_execution` | `action=get`按execution_id查进度及报告，或run_id查历史；`action=stop`停止任务 |

工具列表与调用统一为这8个；旧工具名会拒绝，不是仅隐藏。客户端更新后需重新连接以刷新工具定义。保存和预览不会执行；执行须明确触发。

说明补充流程为context清单→逐接口context→智能体分析→save→汇总added；返回清单不等于完成。源码片段证据验证不保证语义正确，需核验。

字段注释仅含 `<see cref="…"/>` 时，扫描会读取引用目标的真实说明；未解析的类名/属性引用不作为有效说明。已有目录加载时会清理这类占位文字，原引用保留为来源元数据；重新扫描或智能体补充后显示有效说明，证据不足显示“暂无说明”。实际说明、示例及计划快照不作此类替换。

## 计划及执行规则

- 一条计划一个场景。同计划前序提取变量供后续步骤使用，不同计划隔离；名称和中文说明不控制变量范围。
- 用parameters声明真实输入，null待补；input和断言expected支持{{变量}}。数字/布尔/对象保留JSON类型。创建接口能提供的ID仍由extract获取，不手填替代流程。
- 旧计划中仅用于认证请求头的null参数可自动继承环境同名公共头，网页显示“无需重复填写”，继承值不写回参数。单独填写的token优先；明确空字符串/失效值及业务输入不替换。环境未配置或参数还用于正文/断言时仍须补值。
- 每步用apiId指定已导入接口；结构化input、extract、assertions由智能体维护，网页只读。网页保存输入有版本校验，无法借此修改步骤或断言。
- 失败跳过后续依赖步骤，alwaysRun清理仍尝试；取消后不再发送后续或清理请求，已发生副作用不回滚。
- GET支持有界轮询；必要时GET下载检查size/sha256/contentType/fileName，最多读取2MB，不代表文件业务或CAD几何正确。
- 单文件最多50MB，以页面选择后的base64内容存于加密计划，运行时还原字节通过multipart发送，不读取任意磁盘路径。文件变化后须重新选择。
- 含数据行、人工步骤或多个步骤场景的旧计划完整保留但禁止执行，并提示智能体整理。不要省略人工验证再声称流程完整；无法自动完成的测试在智能体汇总为待补项。
- 接口更新影响计划时标记复查；智能体核对后用save_plans及adopt_latest_apis更新。保存时项目或计划版本变化则拒绝覆盖。

## 数据与边界

默认继续使用现有用户数据目录 `%LOCALAPPDATA%\FarmPaperlessSercvice\ApiPilot`，优先环境变量APIVERIFY_DATA_DIR，兼容APIPILOT_DATA_DIR，避免改名丢失旧数据。使用Data Protection及Windows用户密钥保护，不修改业务源码。

仅监听loopback。MCP启用后本机进程均可调用，无token认证。业务服务仍自行验证身份与权限。源码扫描执行目标项目dotnet build --no-restore，可能运行其自定义构建步骤；静态扫描可能遗漏Minimal API、动态注册、外部控制器等，不能宣称完整覆盖。

## 当前回归

```powershell
dotnet run --project tests/AiContract/AiContract.csproj
dotnet build ApiVerifyHost.csproj --no-restore -o test-output/simple-build
# PLAYWRIGHT_PATH可指定已有Playwright模块
node tests/simple-workbench.cjs
powershell -NoProfile -File tests/startup-regression.ps1
```

simple-workbench使用独立数据目录、动态本机端口和临时Web项目，验证扫描、8工具契约、说明补充、计划新建/更新、并发保护、文件上传、6菜单、执行/停止/报告。结果见test-output/simple-result.json。没有调用真实业务服务或真实AI提供商。

旧版integration.cjs/features.cjs/scan-regression.py及tests/legacy保留历史参考，其工具/界面断言不适用于当前收缩版本。当前有效回归为上述命令。

文件上限：50MB指50,000,000字节。网页保存输入的总请求上限为100MB（包括Base64和其他参数）；多个文件合计可能先达到总上限。大文件仍通过网页选择并保存内容，MCP单消息继续限制2MB，智能体生成文件参数后由网页选择文件。当前为内存编码和加密存储方式，选择/保存大文件会增加耗时，业务服务本身也必须允许对应大小。
