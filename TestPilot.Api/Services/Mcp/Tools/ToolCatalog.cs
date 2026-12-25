namespace TestPilot.Api.Services.Mcp.Tools;

internal static class ToolCatalog
{
    private static object RowIds() => new { type = "array", items = new { type = "string" }, minItems = 1,
        uniqueItems = true, description = "省略时执行全部启用组。预检和提交必须使用相同 ID 列表。" };
    /// <summary>生成对外公布的工具列表和参数约束。运行时分派由 McpToolDispatcher 实现，两处工具名称和必填参数应一致。</summary>
    internal static IReadOnlyList<object> GetMcpTools()
    {
        object Text() => new { type = "string" };
        object Choice(params string[] values) => new { type = "string", @enum = values };
        object Schema(object properties, params string[] required) => new { type = "object", properties, required, additionalProperties = false };
        object Tool(string name, string description, object properties, params string[] required) =>
            new { name, description, inputSchema = Schema(properties, required) };
        return new[] {
            Tool("testpilot_list_projects", "列出项目 ID、名称、源码位置和数量。sourceMode=client 时由智能体在本地读取源码。后续操作始终使用选定的 project_id。", new { }),
            Tool("testpilot_scan_apis", "先 preview，核对移除和受影响计划后才用 apply 提交 preview_id。本地源码用 source_mode=client，智能体在本地读取并提交完整 openapi，不传源文件。新版 stdio 可省略 openapi，显式传可信 source_path 在本机构建。已有项目传 project_id，新项目传 source_path，每个 Web 项目单独预览。只有服务器源码使用 server 模式。", new {
                project_id = Text(), action = Choice("preview", "apply"), source_mode = Choice("client", "server"),
                source_path = Text(), preview_id = Text(),
                openapi = new { type = "object", description = "单个项目完整的 OpenAPI 3 JSON 对象。应用将替换目录，请勿提交部分接口或密钥。",
                    properties = new { openapi = Text(), paths = new { type = "object" }, components = new { type = "object" } },
                    required = new[] { "openapi", "paths" }, additionalProperties = true }
            }, "action"),
            Tool("testpilot_get_apis", "搜索接口，指定api_id读完整详情。分页返回total/offset/limit；查询不发送业务请求。", new { project_id = Text(), api_id = Text(), keyword = Text(), group = Text(), offset = new { type = "integer", minimum = 0 }, limit = new { type = "integer", minimum = 1, maximum = 200 } }, "project_id"),
            Tool("testpilot_complete_descriptions", "action=context 获取清单，带 api_id 获取缺失字段和 revision。sourceSchema.status=client 时由智能体阅读本地源码，evidence 只提供相对文件路径:行号。服务器模式先刷新响应结构，evidence 从 sources 摘录至少8字符。逐接口 action=save 提交 project_id/api_id/revision/items，按 added 汇总。", new { action = Choice("context", "save"), project_id = Text(), api_id = Text(), revision = Text(), items = new { type = "array", maxItems = 200, items = new { type = "object", properties = new { id = Text(), description = new { type = "string", maxLength = 500 }, evidence = new { type = "string", minLength = 5 } }, required = new[] { "id", "description", "evidence" }, additionalProperties = false } } }, "action", "project_id"),
            Tool("testpilot_get_plan_context", "仅生成/维护HTTP接口集成测试计划，不生成单元测试，先筛选集成范围。generation_mode=auto/selfTest/testCases。没有测例时用目标、需求和源码做开发自测；有测例时保留用例预期及来源。reference_material传智能体阅读的需求/设计摘录，changes传变更范围。指定generation_id读取生成摘要和缺口。返回projectId/revision，无独立AI调用，不执行。", new { project_id = Text(), plan_id = Text(), generation_id = Text(), generation_mode = Choice("auto", "selfTest", "testCases"), reference_material = Text(), changes = Text(), keyword = Text(), environment_id = Text(), goal = Text(), include_source = new { type = "boolean" }, api_ids = new { type = "array", items = Text() }, test_cases = Text(), test_case_files = new { type = "array", items = Text() } }, "project_id"),
            Tool("testpilot_save_plans", "审查后仅追加检查时传 plans=[] 和 append_assertions，先 preview_only 再以 preview_revision 确认。原子保存接口集成测试计划，不应提交单元测试。新一轮生成提交generation范围/来源/缺口及每条plan.design；仅有缺口或全部输入不属于集成范围时允许plans=[]，后者在generation.summary说明排除理由、不编造缺口。已有计划更新保留id和generationId。project_id/revision来自上下文。同流程差异输入用 dataRowsVersion=1 和 dataRows。拒绝人工/多场景/脚本，不执行请求。", new { project_id = Text(), revision = Text(), auto_prepare = new { type = "boolean", description = "预览并补齐同环境共享配置、同用途样本及唯一选项，须先预览，再带 preview_revision 保存" }, preview_only = new {type="boolean",description="只校验并返回变更清单和 previewRevision，不保存"}, refresh_setup = new { type = "string", description = "更新已复制模板的目标计划 ID。仅传 plans=[] 和此字段，先 preview_only 再以 preview_revision 确认" }, append_assertions=PlanSchema.AppendAssertions(), supplement_batch_id=Text(),preview_revision=Text(),confirm_conversion = new { type = "boolean" }, adopt_latest_apis = new { type = "boolean" }, generation = TestPilotGenerationPolicy.GenerationSchema(), plans = new { type = "array", minItems = 0, maxItems = 50, items = PlanSchema.CompactPlanSchema() } }, "project_id", "revision", "plans"),
            Tool("testpilot_validate_plan", "检查已保存计划的参数、文件、接口、变量和断言，返回就绪错误、projectId、执行目标与执行专用 revision。不发送业务请求。", new { project_id = Text(), plan_id = Text(), data_row_ids = RowIds() }, "project_id", "plan_id"),
            Tool("testpilot_execute_plan", "仅用户明确要求时启动后台执行已保存计划，先用 testpilot_validate_plan 核对项目、计划、环境和地址，传入其 projectId 和 revision，变化后需重新确认。返回executionId，通过testpilot_execution查询或停止；远端副作用不会回滚。", new { plan_id = Text(), project_id = Text(), revision = Text(), data_row_ids = RowIds() }, "plan_id", "project_id", "revision"),
            Tool("testpilot_execution", "action=get按execution_id查询进度及最终报告，或按run_id读取历史报告；action=stop须execution_id，停止后续请求。按 batch_id 分页查看分支和源码行，offset 每次加 100。history 列历史，compare 用 run_id 或 batch_id 与 baseline_id 比较，ignore 忽略动态字段。diagnose 读取 run_id 失败证据，record_diagnosis 用 revision 和 diagnosis 保存结论。impact 分析 Git，resources 查看测试资源，quality 按 generation_id 查看功能测试点，audit 按可选 plan_id 审查测试有效性（offset 每页50条），gaps 按 batch_id 分页读取补测线索。", new { project_id = Text(), action = Choice("get", "stop", "history","compare","diagnose","record_diagnosis","impact","resources","quality","audit","gaps"),
                plan_id=Text(), generation_id=Text(), baseline_id=Text(), revision=Text(), mode=Choice("worktree","commit","range"), from=Text(), to=Text(),
                ignore=new { type="array", items=Text() }, diagnosis=Schema(new {category=Text(),evidence=Text(),recommendation=Text()},"category","evidence","recommendation"), execution_id = Text(), run_id = Text(), batch_id = Text(), offset = new { type = "integer", minimum = 0 } }, "action", "project_id")
        };
    }
}
