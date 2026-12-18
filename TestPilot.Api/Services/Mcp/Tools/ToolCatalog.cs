namespace TestPilot.Api.Services.Mcp.Tools;

internal static class ToolCatalog
{
    /// <summary>生成对外公布的工具列表和参数约束。运行时分派由 McpToolDispatcher 实现，两处工具名称和必填参数应一致。</summary>
    internal static IReadOnlyList<object> GetMcpTools()
    {
        object Text() => new { type = "string" };
        object Choice(params string[] values) => new { type = "string", @enum = values };
        object Schema(object properties, params string[] required) => new { type = "object", properties, required, additionalProperties = false };
        object Tool(string name, string description, object properties, params string[] required) =>
            new { name, description, inputSchema = Schema(properties, required) };
        return new[] {
            Tool("testpilot_list_projects", "列出项目 ID、名称、源码路径和数量。根据用户指定的目标选择 project_id，后续调用始终使用同一个 ID。", new { }),
            Tool("testpilot_scan_apis", "扫描接口。action=preview返回变更和previewId，不写入；确认后action=apply提交preview_id。preview传project_id使用该项目绑定，或传source_path按来源发现项目。apply沿用预览的目标项目。", new { project_id = Text(), action = Choice("preview", "apply"), source_path = Text(), preview_id = Text() }, "action"),
            Tool("testpilot_get_apis", "搜索接口，指定api_id读完整详情。分页返回total/offset/limit；查询不发送业务请求。", new { project_id = Text(), api_id = Text(), keyword = Text(), group = Text(), offset = new { type = "integer", minimum = 0 }, limit = new { type = "integer", minimum = 1, maximum = 200 } }, "project_id"),
            Tool("testpilot_complete_descriptions", "使用当前智能体补说明。action=context先从绑定源码更新已有接口的响应结构并展开data，sourceSchema报告更新/未确定/失败；无api_id返回全项目任务清单，有api_id返回缺失字段/源码/revision。智能体分析后action=save提交project_id/api_id/revision/items。保留已有说明，不执行业务接口。先读后存、逐个完成，added才算说明保存数。", new { action = Choice("context", "save"), project_id = Text(), api_id = Text(), revision = Text(), items = new { type = "array", maxItems = 200, items = new { type = "object", properties = new { id = Text(), description = new { type = "string", maxLength = 500 }, evidence = new { type = "string", minLength = 8 } }, required = new[] { "id", "description", "evidence" }, additionalProperties = false } } }, "action", "project_id"),
            Tool("testpilot_get_plan_context", "仅生成/维护HTTP接口集成测试计划，不生成单元测试，先筛选集成范围。generation_mode=auto/selfTest/testCases。没有测例时用目标、需求和源码做开发自测；有测例时保留用例预期及来源。reference_material传智能体阅读的需求/设计摘录，changes传变更范围。指定generation_id读取生成摘要和缺口。返回projectId/revision，无独立AI调用，不执行。", new { project_id = Text(), plan_id = Text(), generation_id = Text(), generation_mode = Choice("auto", "selfTest", "testCases"), reference_material = Text(), changes = Text(), keyword = Text(), environment_id = Text(), goal = Text(), include_source = new { type = "boolean" }, api_ids = new { type = "array", items = Text() }, test_cases = Text(), test_case_files = new { type = "array", items = Text() } }, "project_id"),
            Tool("testpilot_save_plans", "原子保存接口集成测试计划，不应提交单元测试。新一轮生成提交generation范围/来源/缺口及每条plan.design；仅有缺口或全部输入不属于集成范围时允许plans=[]，后者在generation.summary说明排除理由、不编造缺口。已有计划更新保留id和generationId。project_id/revision来自上下文。拒绝数据驱动/人工/多场景/脚本，不执行请求。", new { project_id = Text(), revision = Text(), adopt_latest_apis = new { type = "boolean" }, generation = TestPilotGenerationPolicy.GenerationSchema(), plans = new { type = "array", minItems = 0, maxItems = 50, items = PlanSchema.CompactPlanSchema() } }, "project_id", "revision", "plans"),
            Tool("testpilot_validate_plan", "检查已保存计划的参数、文件、接口、变量和断言，返回就绪错误、projectId、执行目标与执行专用 revision。不发送业务请求。", new { project_id = Text(), plan_id = Text() }, "project_id", "plan_id"),
            Tool("testpilot_execute_plan", "仅用户明确要求时启动后台执行已保存计划，先用 testpilot_validate_plan 核对项目、计划、环境和地址，传入其 projectId 和 revision，变化后需重新确认。返回executionId，通过testpilot_execution查询或停止；远端副作用不会回滚。", new { plan_id = Text(), project_id = Text(), revision = Text() }, "plan_id", "project_id", "revision"),
            Tool("testpilot_execution", "action=get按execution_id查询进度及最终报告，或按run_id读取历史报告；action=stop须execution_id，停止后续请求。只看结果不会触发执行。", new { project_id = Text(), action = Choice("get", "stop"), execution_id = Text(), run_id = Text() }, "action", "project_id")
        };
    }
}
