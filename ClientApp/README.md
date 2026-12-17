# ApiVerify Vue 工作台

这个目录是独立的前端预览工程，采用 Vue 3、TypeScript、Vite、Pinia、Vue Router、Axios 和 Element Plus。原工作台仍从 `wwwroot/` 提供页面。预览工程独立构建，不需要更改默认启动脚本或复制前端文件。

## 启动

在仓库根目录执行。当前验证环境为 Windows、.NET 10 SDK、Node.js 24 和 npm 11。

| 用途 | PowerShell 命令 | 地址 | 数据 |
| --- | --- | --- | --- |
| 原版演示 | VS 中启动 `ApiVerifyHost` 或运行 `dotnet run --project ApiVerifyHost.csproj` | http://127.0.0.1:17881 | 现有工作区 |
| Vue 预览 | `.\ClientApp\Start-Preview.ps1` | http://127.0.0.1:17882 | `test-output/vue-sidecar/preview-data/` |
| 前端热更新 | `npm --prefix ClientApp run dev` | http://127.0.0.1:5173 | 共用预览工作区 |

日常开发只需运行热更新命令。首次使用先执行 `npm --prefix ClientApp ci`。在 `ClientApp` 目录内可直接运行 `npm run dev`。启动脚本会检查 17882 上的 ApiVerify 服务，未启动时自动构建并启动独立后端，等接口就绪后再启动 Vite。请用 5173 打开开发页面。

按 Ctrl+C 会结束本次命令启动的后端。如果 17882 已有独立启动的预览服务，开发命令会复用它，退出时也会保留它。修改后端代码后，请重启启动该后端的命令。直接执行 `vite` 会跳过后端启动步骤。

预览脚本首次运行时安装缺失的依赖，构建两个前端入口和独立的 .NET 宿主，随后在当前终端启动预览。用 Ctrl+C 停止。已有构建且源码未变化时可以加 `-SkipBuild`。更新依赖锁文件后请先运行 `npm --prefix ClientApp ci`。

- 预览的 `--webroot` 指向 `ClientApp/dist/`。脚本只在当前进程中临时覆盖 `APIVERIFY_DATA_DIR`，结束时恢复。请勿把产物复制到 `wwwroot/`。
- 预览首次打开时不会看到演示工作区已有的计划和执行记录。预览目录跨重启保留，清空 `test-output/` 会一并删除预览数据。
- Vite 只代理 `/api` 和 `/access` 到 17882。预览环境和演示环境的数据分开，但主动执行计划仍会访问该计划指定的服务，可能修改目标服务的数据。
- 工作台和登录页共用一次 Vite 构建，分别从 `/` 和 `/login.html` 访问。两个入口共享 Vue、Element Plus 等依赖。
- 启用局域网访问时，宿主启动后会按 `dist/.vite/manifest.json` 中的 `login.html` 依赖关系放行登录所需的共享脚本和样式。部署时请保留完整的 `dist/`（包括 `.vite/`），更新产物后重启局域网宿主。原版 `wwwroot/` 沿用固定资源路径。

## 目录和维护入口

```text
ClientApp/
├── Start-Preview.ps1           独立构建、隔离数据和预览启动
├── scripts/dev.mjs             开发时检查或启动隔离后端，再启动 Vite
├── index.html / login.html     工作台和登录入口
├── vite.config.ts              本地代理、两个入口的构建配置
├── app.css                     工作台布局、深色主题及 Element Plus 变量
├── public/                     静态图标
├── src/
│   ├── main.ts / login.ts      Vue 挂载及组件样式按需引入
│   ├── App.vue                 项目选择、导航和执行进度入口
│   ├── api/http.ts             HTTP 请求、错误处理与提示
│   ├── router/                 六个主视图的内存路由，刷新回总览
│   ├── stores/workbench.ts     工作区快照、分项目筛选、导航及清理
│   ├── layouts/Sidebar.vue     按分类展示接口、计划及执行记录
│   ├── components/             参数输入、场景依据、模型树、角色和进度
│   ├── types/                  工作区、执行准备和报告的接口类型
│   ├── utils/                  类型推断、输入检查、Schema 解析和展示
│   └── views/
│       ├── Overview.vue        最新结果、筛选与重跑预选
│       ├── Apis.vue            接口、参数和响应结构
│       ├── Plans.vue           计划详情和操作面板切换
│       ├── PlanEditor.vue      单计划输入、角色、预检与确认执行
│       ├── Preparation.vue     集中准备、定向复用和原子保存
│       ├── Batch.vue           批量预检、分类勾选与顺序确认
│       ├── Generate.vue        生成给智能体的任务描述
│       ├── Generation.vue      来源、关联计划和覆盖缺口
│       ├── Reports.vue         执行详情及 HTML 导出
│       ├── Cleanup.vue         接口、计划与执行记录清理
│       ├── Mcp.vue             MCP 连接设置和工具清单
│       ├── Settings.vue        项目、环境、公共请求头和角色配置
│       └── Login.vue           访问密码登录
└── dist/                       构建产物，Git 忽略
```

模板直接使用 `el-button`、`el-input`、`el-select`、`el-form`、`el-dialog`、`el-tag`、`el-statistic` 等组件。新增组件时在所在页面导入，并在对应入口引入样式。文件选择、部分筛选与勾选、折叠详情以及执行和删除确认沿用浏览器原生控件，兼容现有键盘交互、有效性检查和回归用例。

编辑时保留读取到的计划和环境版本。单计划保存提交全部输入和发生变化的角色。集中准备只传改动字段，避免把文件元数据当成文件内容写回。批量执行会重新检查所选计划，按展示顺序确认后才启动任务。关闭进度面板只停止前端轮询。

## 构建和回归

```powershell
npm --prefix ClientApp ci
npm --prefix ClientApp run build
```

构建先执行 `vue-tsc --noEmit`，再执行一次 `vite build`，同时生成工作台、登录页和资源清单。若只改前端，运行 `npm --prefix ClientApp run format` 统一格式。

现有 `tests/simple-workbench.cjs` 使用本地 HTTP 测试服务和 Edge。运行前准备好 Playwright，将 `PLAYWRIGHT_PATH` 指向其模块目录，或确保仓库根目录能直接加载该模块。在仓库根目录的独立 PowerShell 终端执行下列命令，测试结束后关闭该终端，避免将临时网页根目录传给其他宿主。

```powershell
dotnet build ApiVerifyHost.csproj -o test-output/vue-sidecar/host -v:q
$env:APIPILOT_HOST_DLL = (Resolve-Path 'test-output/vue-sidecar/host/ApiVerifyHost.dll').Path
$env:ASPNETCORE_WEBROOT = (Resolve-Path 'ClientApp/dist').Path
$env:APIVERIFY_TEST_STATE_ROOT = [IO.Path]::GetTempPath()
node tests/simple-workbench.cjs
```

从 `test-output/simple-host.log` 核对加载的路径包含 `ClientApp\dist`。测试包含项目隔离、输入复用、文件上传、角色切换、并发版本冲突、批量执行、报告和清理。测试数据位于临时工作区，不调用真实 AI 或业务服务。
