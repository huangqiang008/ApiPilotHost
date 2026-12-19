# TestPilot.Web

Vue 3、TypeScript、Pinia、Vue Router、Element Plus 和 Vite 构成默认工作台。`index.html` 与 `login.html` 是两个独立入口。

## 登录与布局

自动启动的预览后端有独立的工作区和账号。复用已运行的后端时，使用该服务的工作区和账号。首次在本机打开页面时创建账号，已配置访问密码时按根目录 README 的说明使用 admin 登录。登录页和应用入口都通过 `/access/session` 读取会话，工作台 API 返回 401 时重新登录。

主菜单、顶部导航和右侧内容区位于 `src/layouts/WorkspaceLayout.vue`。接口、计划和记录的二级目录由 `src/layouts/Sidebar.vue` 渲染。桌面可以折叠主菜单，窄屏下二级目录改为抽屉。

顶部标签按菜单打开顺序排列，总览固定保留。每个菜单通过独立的 KeepAlive 缓存当前面板，搜索条件和滚动位置按标签保留。普通菜单切换复用页面，打开指定计划、报告或子面板会替换该菜单的当前内容。关闭标签释放缓存，工作台刷新重建所有页面，切换项目只保留总览和当前菜单并重新加载。草稿仅保存在内存中。

## 在线调试接口

在「API 接口」选择一个接口，点击「调试接口」，选好环境并填写参数后点击「发送请求」。切换回「接口文档」可对照字段说明，当前接口的输入会保留。切换接口后需要重新填写参数。

工作台通过 `POST /api/testpilot/apis/debug` 接收项目、接口、环境和本次输入，使用服务端保存的地址与公共请求头发送一次真实请求。修改类请求会先提示确认。请求体支持 JSON、文本、普通表单、multipart 附件和二进制文件流。单文件上限为 50 MB，编码后的请求上限为 100 MB。响应沿用执行引擎的 2 MB 读取上限和敏感字段遮盖规则。

当前项目最近 10 次调试结果保留在浏览器内存中，按接口查看，可手动清空。切换项目或重新载入网页会清空记录。调试无需创建计划，也不会写入计划执行记录。

## 界面组件与浏览器能力

主菜单、已打开的页面和窄屏目录分别由 `ElMenu`、`ElTabs`、`ElDrawer` 渲染。窄屏下用 Vue 的 `Teleport` 将同一个目录移入抽屉，避免重建搜索和分组状态。

下拉框使用 `ElSelect` 与 `ElOption`。有业务含义的空字符串（全部分类、待填写、默认认证）作为可选项保留。参数编辑使用 `ElForm` 和 `ElFormItem`，数字参数用 `ElInput` 保留输入中的文本，再按声明类型校验。单条保存只检查当前计划，保存全部时检查整个表单。删除和执行确认使用 `ElMessageBox`，取消不会发起操作。

| 场景 | 保留的浏览器能力和原因 |
|---|---|
| 选择和读取文件 | `ElUpload` 调起系统文件选择器。关闭自动上传，通过 `FileReader` 在本地读取用户选择的文件，用 `Blob.size` 计算提交数据的字节数，保存时沿用既有接口。 |
| 导出报告 | `ElLink` 传递 `download`，浏览器负责下载和保存服务端生成的 HTML 文件。 |
| 复制配置、任务描述 | `ElButton` 触发 `navigator.clipboard.writeText`，系统剪贴板访问由浏览器授权。 |
| 登录与导航 | `ElInput` 的 `autocomplete` 交给密码管理器。登录页和工作台是两个独立入口，通过浏览器地址切换。标题、窗口宽度和滚动位置由浏览器提供。 |
| 新建环境 | 使用 `crypto.getRandomValues` 为尚未保存的环境生成随机标识。 |

页面结构和静态内容保留 HTML 语义标签。标题、导航和列表表达文档层级，`pre` 和 `code` 展示接口数据与代码，`img` 和 SVG 展示品牌图形。这些是展示和布局选择。

在仓库根目录运行 `node tests/element-controls.cjs` 可复查 Vue 模板中的直接原生控件、组件导入和浏览器弹窗调用。组件内部渲染的 HTML 不计入模板检查。

## 开发和验收

在仓库根目录执行下列命令。`npm run dev` 优先复用 `.env.development` 中 `VITE_MCP_ORIGIN` 指向的 TestPilot 后端（默认 `127.0.0.1:8001`）。此时页面上的修改会写入该服务的工作区。若端口空闲，则在该地址启动仅监听回环地址的隔离预览后端。Vite 在 5173 端口代理 `/api` 与 `/access`，保留 Host 和 Origin。

自动启动的预览后端与 `scripts/Start-Preview.ps1`（端口 17882）共用 `test-output/vue-sidecar/preview-data/data` 下的 SQLite 数据库 `apiverify.db` 和附件目录 `objects`。两种启动方式均覆盖主服务的数据库连接设置。要在 8001 服务运行时单独预览，可在当前终端设置 `$env:VITE_MCP_ORIGIN = 'http://127.0.0.1:17882'` 后运行开发命令。

```powershell
npm.cmd --prefix TestPilot.Web ci
npm.cmd --prefix TestPilot.Web run dev
```

单独构建使用 `npm.cmd --prefix TestPilot.Web run build`，会先执行类型检查。若需要同时验收后端和静态页面，可单独运行 `.\scripts\Start-Preview.ps1`。日常工作台使用 `.\scripts\Start-TestPilot.ps1`。生产发布由 API 项目将完整 dist 复制到 wwwroot，其中 `.vite/manifest.json` 用于确定登录页可匿名访问的资源。

## 文件职责

| 目录 | 职责 |
|---|---|
| src/api | 按模块封装请求和下载地址。HTTP 错误和登录失效由 http.ts 统一处理 |
| src/types | 按功能划分类型。写入参数集中在 requests.ts |
| src/stores、src/router | 工作区、项目切换和页面导航 |
| src/views、src/components、src/layouts | 页面、通用组件和布局 |
| src/composables、src/utils | 消息提示、展示、参数与模型处理 |
| src/assets、src/styles、public | 编译资源、全局主题、原样发布的文件 |

`.env.development` 提供本机预览地址，`.env.production` 默认使用同源 API。`VITE_*` 会进入浏览器产物，请勿写入凭据。修改登录页依赖后需要重新构建并重启宿主，运行 `tests/lan-access.cjs` 检查匿名资源范围。
