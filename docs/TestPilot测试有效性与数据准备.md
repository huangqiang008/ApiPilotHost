# TestPilot 测试有效性与数据准备

## 从工作台开始

| 入口 | 如何使用 |
| --- | --- |
| 总览 → 测试有效性审查 | 按启用组查看待核对步骤、规则提示、同版本完整报告。点计划名查看原步骤。 |
| AI 计划 → 计划详情 → 智能体任务 | 选择有效性审查、响应与附件、准备数据和模板或状态流转，复制给已连接的 MCP 智能体。 |
| 总览 → 测试数据管理 → 数据准备模板 | 查看可复用的前置步骤、来源计划、环境和复用指令。 |
| 执行记录 → 步骤结果 | 查看结构校验失败字段、附件断言、操作前后状态和复用时跳过的步骤。 |

更新服务后重新加载客户端的 MCP 工具定义。沿用原有 9 个工具。初筛和执行由 TestPilot 完成，语义复核、识别业务条件与设计计划由接入的智能体完成。工作台不在后台自行调用模型。保存和预览不会访问被测接口。

## 一、审查与只追加断言

用 `testpilot_execution` 传 `{"action":"audit","project_id":"local"}`，可加 `plan_id`，按 `offset` 每页 50 条。初筛检查仅 HTTP、存在性或通用状态字段断言，重复断言，弱测试点映射，下载缺内容检查，写操作缺后续查询及负例前后缺查询。启用组分别检查，跳过清理步骤。按请求方法推测写操作可能产生误报，后续查询是否验证了同一对象也需要复核。未命中规则不代表需求已验证。

智能体用 `testpilot_get_plan_context` 读取需求、来源、接口及计划。需要源码时传 `include_source=true`，大型项目可用 `api_ids` 缩小范围。对照审查结果中的 `runId` 读取报告，逐项给出依据、误报和拟新增的检查。仅追加检查时可向 `testpilot_save_plans` 提交以下结构。

```json
{
  "project_id": "local",
  "revision": "上下文返回的版本",
  "plans": [],
  "preview_only": true,
  "append_assertions": {
    "planId": "导入计划ID",
    "additions": [{
      "stepId": "read",
      "evidence": "按原用例核对导入后的产品编码",
      "assertions": [
        {"kind":"jsonPath","path":"$.data.code","operator":"equals","expected":"{{productCode}}"}
      ]
    }]
  }
}
```

可在每个追加项传 `rowId`，省略时追加到公共断言。一次限同一计划最多 100 条检查。公共断言增加时，原有组断言的测试点索引会随之移动。预览返回 `saved=0`。核对后保持载荷不变，去掉 `preview_only`，提交 `preview_revision`，值取预览的 `previewRevision`。版本或内容改变后重新预览。不得混用整计划替换、采集补测、接口升级。涉及新增步骤或调整流程时走完整计划预览。

## 二、响应结构

在普通 API 步骤中声明 `"validateResponse":true`。执行时从计划快照按实际 HTTP 状态码、状态码范围、default 的顺序匹配响应，再选 JSON 媒体类型。报告在原断言之后增加一项结构结果。旧计划默认关闭。缺少响应定义会阻止预检，缺少匹配模型、无效 JSON 或结构不符会使步骤失败。204、205、304 可以按未声明内容的空响应验证。

已检查本地 components/schemas 引用、对象必填字段、数组元素、基础类型、nullable、枚举、additionalProperties、allOf、anyOf 和 oneOf。可选字段缺失不判错。未覆盖完整 JSON Schema 规范，例如格式、数值范围和字符串正则约束。业务成功码和关键字段仍需单独断言。

## 三、附件内容

GET 下载步骤设置 `kind=download`，仍可校验 size、sha256、contentType 和 fileName。下例为步骤片段。

```json
{
  "kind":"download",
  "attachment":{"format":"xlsx","sheet":"产品"},
  "assertions":[
    {"kind":"jsonPath","path":"$.content.headers.A","operator":"equals","expected":"编码"},
    {"kind":"jsonPath","path":"$.content.rowCount","operator":"equals","expected":2},
    {"kind":"jsonPath","path":"$.content.rows[0].A","operator":"equals","expected":"P01"}
  ]
}
```

- `csv` 读取逗号分隔文本，支持引号、换行和 UTF-8。未提供编码标记时按 UTF-8 读取。
- `xlsx` 默认第一张工作表，可按名称选择。首个有内容的行作为表头，数据行从下标 0 开始。值使用存储文本，保留实际列号。日期和公式使用原始值或缓存，不计算公式，不渲染 Excel 格式。不支持旧版 xls。
- `zip` 可断言 `$.content.count`、`$.content.entries[0].name`、`.size`、`.sha256`，顺序为压缩包条目顺序，不计目录。不会把文件解压到磁盘。
- 保留单次响应 2,000,000 字节限制。压缩包至多 500 项，声明展开大小合计最多 12,000,000 字节。表格限制 10,000 条数据、每行 512 个单元格、合计 100,000 个单元格。格式错误、超限或找不到工作表时失败。文件正文和单元格实际值不写入报告，预期、说明及依据仍需避免填写敏感内容。

## 四、自动准备数据

以下为相邻步骤示例。被测查询需能准确限定条件，按实际契约添加业务成功断言。

```json
[
  {
    "id":"find","name":"查询可复用分类","apiId":"GET:/category/search",
    "input":{"query":{"name":"{{label}}"}},
    "lookup":{"matchesPath":"$.data[?name={{label}}]","idPath":"$.id","createStepId":"seed"},
    "assertions":[{"kind":"httpStatus","operator":"equals","expected":200}]
  },
  {
    "id":"seed","name":"新建分类","apiId":"POST:/category",
    "input":{"body":{"name":"{{label}}"}},
    "extract":[{"name":"categoryId","jsonPath":"$.id"}],
    "resource":{"name":"分类","idVariable":"categoryId","policy":"keep"},
    "assertions":[{"kind":"httpStatus","operator":"equals","expected":201}]
  }
]
```

查询成功且匹配数组为空才执行紧邻的创建步骤。唯一匹配时从该项读取 ID，后续统一引用 `{{categoryId}}`。多个匹配、异常响应、筛选字段缺失或无效 ID 会阻断依赖步骤。新建专用的配置步骤须连续跟在创建步骤后，声明 `"onlyWhenCreated":"seed"`，不能向后提取变量。复用时跳过创建、这些配置和该资源的清理。

清理由原有 resource 的 keep、manual 或 always 决定，只有本次新建且确认的 ID 能进入相应清理流程。普通业务步骤仍会执行，若操作会修改或删除原始记录，请用独立创建数据的计划。查询与创建是两次 HTTP 请求，跨任务并发需要被测端保证唯一性。

## 五、复用模板

在来源计划上声明 `"setupTemplate":{"name":"准备分类","lastStepId":"seed"}`，包含开头到指定步骤的公共准备流程以及绑定的清理。可复用模板应通过角色和参数取值，避免内嵌凭据和文件。组专属断言、负例和未确认的业务条件不能直接带入新计划。

通过上下文的 `setupTemplates` 查询来源。在新计划内传 `"useSetupFrom":"来源计划ID"`，提交自己的业务步骤。先预览再确认，流程按准备、业务、对应清理的顺序展开。仅同项目、同环境可复用。缺少的参数声明会复制并留空待填，来源计划中的参数值和文件不会继承。目标步骤 ID 不能与模板冲突。保存为独立副本，后续修改来源不会改写已有副本。

## 六、业务状态流转

先从需求和源码列出允许和拒绝的路径、操作权限及可观察结果。每条路径用单独计划，输入差异可用数据组。示例在同一对象的两次 GET 之间放置发布步骤。

```json
{
  "id":"publish","name":"发布","apiId":"POST:/product/publish",
  "input":{"query":{"id":"{{productId}}"}},
  "transition":{"beforeStepId":"before","afterStepId":"after","path":"$.data.state","from":"draft","to":"live"},
  "assertions":[{"kind":"httpStatus","operator":"equals","expected":200}]
}
```

前后紧邻的 GET 必须使用同一接口、角色和输入，并带有各自的成功检查。执行时追加前后状态断言，不改变保存的步骤。前置状态不满足时跳过操作。异步完成可在后置 GET 使用原有 poll。拒绝场景设置 `rejected=true`、相同的 from 和 to，并明确断言 HTTP 错误码或业务失败值。只有拒绝符合预期且复查状态未变才算通过。两个 GET 与操作是否指向同一业务实体、业务码是否确实表示失败，需要按接口语义复核。

