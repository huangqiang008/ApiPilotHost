# 02　API 接口扫描与更新

[全部图示](./index.html) · [查看交互图](./02-API接口扫描与更新.html) · [编辑图源](./02-API接口扫描与更新.workflow.json)

扫描分成预览和应用两次操作。预览阶段会构建项目、生成接口定义并计算差异，正式项目目录只在应用成功后更新。

## 一次扫描经过哪些环节

| 环节 | 输入与输出 | 出错时先检查 |
| --- | --- | --- |
| 发现项目 | 源码目录或项目文件 → 按路径排序的 Web 项目 | 路径是否存在，项目 SDK 是否符合筛选条件 |
| 构建与导出 | 针对每个目标执行 `dotnet build --no-restore`，再运行独立导出工具 | 先区分目标项目编译错误、导出工具错误和程序集加载错误 |
| 导入与比较 | 读取临时 OpenAPI，在副本中合并目录、计算变更 | 查看单个项目的失败原因、绑定路径与接口定义 |
| 应用 | `previewId` 对应的成功项目 → 正式目录和待复查计划 | 确认预览未过期，项目绑定和版本未变化 |

## 一个目录包含两个 Web 项目时

假设目录中 A 项目构建成功，B 项目缺少依赖。预览会分别列出 A 的接口差异和 B 的失败原因。确认应用只能更新成功项，B 的目录保持原状。若 A 的计划在预览后被修改，提交检查会拒绝整批成功项，需重新预览。

## 预览何时失效

预览只存在于当前服务进程，有效期 15 分钟。服务重启后需重新扫描。版本包含来源路径、接口、模型和计划，新增执行报告本身不会使扫描预览失效。

## 源码入口

- [TestPilot.Api/Services/ApiCatalog/TestPilotProjectScanner.cs](../../TestPilot.Api/Services/ApiCatalog/TestPilotProjectScanner.cs)
- [tools/TestPilot.Export/Program.cs](../../tools/TestPilot.Export/Program.cs)
- [tools/TestPilot.Export/ResponseDataInference.cs](../../tools/TestPilot.Export/ResponseDataInference.cs)
- [TestPilot.Api/Services/ApiCatalog/TestPilotOpenApiImporter.cs](../../TestPilot.Api/Services/ApiCatalog/TestPilotOpenApiImporter.cs)
- [TestPilot.Api/Services/ApiCatalog/TestPilotScans.cs](../../TestPilot.Api/Services/ApiCatalog/TestPilotScans.cs)

**关联图**　[03 AI 自动补全接口说明](./03-AI自动补全接口说明.html) · [07 接口变更与计划复查](./07-接口变更与计划复查.html)

> 源码基准为 2026 年 12 月 16 日工作区，包含未提交改动。图中引用使用独立的本地校验快照 `3b8dbeae95`，项目基线为 `8035640`。
