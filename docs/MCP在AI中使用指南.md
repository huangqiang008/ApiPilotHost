# MCP在AI中使用指南

## 测试范围

只设计通过公开HTTP接口执行的集成测试，不生成单元测试。两种生成模式和计划维护均先筛选集成价值：业务链路、跨接口状态和数据，以及HTTP与鉴权/数据库/存储/队列/外部服务交互。单接口可属于集成测试；纯函数、内部方法、mock隔离逻辑、简单字段空值/长度/类型穷举不单独生成计划。HTTP契约、权限及非法操作后持久数据不变等有依据的代表性负例可纳入，须说明集成边界和可观察预期。

已有用例保留原编号、出处和预期；排除的单元测试及理由写入`generation.summary`，不计入集成覆盖、不放入`generation.gaps`。若全部输入均属范围外，可提交`plans:[]`和完整`generation`（摘要、来源及空缺口数组），不编造集成场景。真正范围内但缺条件的集成测试仍记录缺口。现有历史计划不自动删除。此为智能体语义设计规则，保存校验不按名称或步骤数自动判定层级。

先启动工作台，在MCP页面启用并复制客户端配置。无需另配AI服务。

## 八个MCP工具

| 工具 | 作用及操作 |
|---|---|
| `apiverify_scan_apis` | `action=preview`扫描并返回预览；`action=apply`提交preview_id应用。支持source_path，省略用项目绑定 |
| `apiverify_get_apis` | 按keyword/group搜索，offset/limit分页；有api_id返回详情 |
| `apiverify_complete_descriptions` | `action=context`先从源码更新响应结构、展开data，再取全项目清单或指定api_id的缺失字段；`action=save`提交project_id/api_id/revision/items |
| `apiverify_get_plan_context` | 列计划和环境；plan_id读计划；goal或include_source=true读取设计源码。返回projectId/revision |
| `apiverify_save_plans` | project_id/revision/plans原子保存；无id创建，有id更新；adopt_latest_apis=true表示已复查并采用最新接口 |
| `apiverify_validate_plan` | plan_id检查执行就绪，不发送请求 |
| `apiverify_execute_plan` | plan_id明确启动后台执行，返回executionId |
| `apiverify_execution` | `action=get`按execution_id查进度及报告，或run_id查历史；`action=stop`停止任务 |

工具列表与调用统一为这8个；旧工具名会拒绝，不是仅隐藏。客户端更新后需重新连接以刷新工具定义。保存和预览不会执行；执行须明确触发。

说明补充流程为context清单→逐接口context→智能体分析→save→汇总added；返回清单不等于完成。源码片段证据验证不保证语义正确，需核验。

## 计划及执行规则

- 一条计划一个场景。同计划前序提取变量供后续步骤使用，不同计划隔离；名称和中文说明不控制变量范围。
- 用parameters声明真实输入，null待补；input和断言expected支持{{变量}}。数字/布尔/对象保留JSON类型。创建接口能提供的ID仍由extract获取，不手填替代流程。
- 每步用apiId指定已导入接口；结构化input、extract、assertions由智能体维护，网页只读。网页保存输入有版本校验，无法借此修改步骤或断言。
- 失败跳过后续依赖步骤，alwaysRun清理仍尝试；取消后不再发送后续或清理请求，已发生副作用不回滚。
- GET支持有界轮询；必要时GET下载检查size/sha256/contentType/fileName，最多读取2MB，不代表文件业务或CAD几何正确。
- 单文件最多50MB，以页面选择后的base64内容存于加密计划，运行时还原字节通过multipart发送，不读取任意磁盘路径。文件变化后须重新选择。
- 含数据行、人工步骤或多个步骤场景的旧计划完整保留但禁止执行，并提示智能体整理。不要省略人工验证再声称流程完整；无法自动完成的测试在智能体汇总为待补项。
- 接口更新影响计划时标记复查；智能体核对后用save_plans及adopt_latest_apis更新。保存时项目或计划版本变化则拒绝覆盖。


## 示例

### 两种生成入口

无正式测例也可以生成开发自测：`apiverify_get_plan_context`传`generation_mode:"selfTest"`、`environment_id`和简短`goal`；按实际资料补充`reference_material`（带出处和版本的需求/设计摘录）及`changes`（本次变更范围）。先确定MCP当前项目与目标一致。源码为有限静态检索，智能体按需继续阅读，不宣称完整覆盖。

已有测试用例：传`generation_mode:"testCases"`及`test_cases`或`test_case_files`。缺用例会拒绝此模式；`auto`按是否提供测例选择模式，不自动要求用户补正式用例。返回测例原文及可读取的相关源码；源码不可读时明确披露，测例仍保留。Word/PDF/Excel及平台内容由智能体读取后传入文本摘录。

新一轮生成通过`apiverify_save_plans`一次提交：

```json
{
  "project_id": "从上下文读取",
  "revision": "从上下文读取",
  "generation": {
    "mode": "selfTest",
    "goal": "订单取消开发自测",
    "summary": "仅分析订单取消；支付后规则未明确，保留缺口",
    "sources": [{"id":"R1","kind":"requirement","location":"需求.md#取消订单","version":"v2","excerpt":"仅待支付订单允许取消"}],
    "gaps": [{"scenario":"已支付订单取消","reason":"退款处理规则待确认","impact":"无法证明支付后处理正确"}]
  },
  "plans": []
}
```

上例仅保存缺口，不创建占位计划。可执行计划仍按原schema提供，额外填写`design:{scenario,preconditions,operations,expectedResult,basis,sourceIds,pendingConfirmations}`。basis为requirement/design/testCase/contract/implementation，与sourceIds对应来源类型一致。已有用例模式的sources必须包含testCase来源，location保留用例编号/链接，version记录实际版本或未知，excerpt保留依据。

服务器验证来源引用、类型、字段和版本，不自动证明语义正确。pendingConfirmations不为空时允许保存、禁止执行；真实输入缺失用null参数。不能自动形成完整计划的内容放generation.gaps，不能删掉必要步骤冒充已覆盖。保存后返回generation.id，各计划的generationId由服务器关联。按plan_id或generation_id重新读取可查看详细来源和缺口；列计划上下文也返回生成记录摘要。

更新计划保留ID及原generationId/design；旧客户端省略两者时服务器继承，防止更新丢失来源。新生成记录与计划同一事务保存，旧revision、外项目生成ID或不存在的sourceIds会拒绝。生成、保存、校验均不发业务请求，execute_plan仍须明确执行意图。

扫描：`{action:"preview",source_path:"D:\\Project"}`，读取结果后用apply提交preview_id。

生成：get_plan_context传environment_id和goal；智能体阅读返回源码并结合用户文档设计，save_plans提交project_id/revision/plans。

修改：get_plan_context传plan_id，保留原id修改，再save_plans。版本过期须重新读取，不能直接重试覆盖。

执行：validate_plan→用户明确要求后execute_plan→execution(action=get)查询。停止用execution(action=stop)。
