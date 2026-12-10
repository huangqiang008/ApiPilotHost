# MCP在AI中使用指南

先启动工作台，在MCP页面启用并复制客户端配置。无需另配AI服务。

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

扫描：`{action:"preview",source_path:"D:\\Project"}`，读取结果后用apply提交preview_id。

生成：get_plan_context传environment_id和goal；智能体阅读返回源码并结合用户文档设计，save_plans提交project_id/revision/plans。

修改：get_plan_context传plan_id，保留原id修改，再save_plans。版本过期须重新读取，不能直接重试覆盖。

执行：validate_plan→用户明确要求后execute_plan→execution(action=get)查询。停止用execution(action=stop)。
