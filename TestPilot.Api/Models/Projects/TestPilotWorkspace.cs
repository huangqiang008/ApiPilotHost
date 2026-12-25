using System.Text.Json;

namespace TestPilot.Api.Models.Projects;

/// <summary>
/// 本地接口工作区，保存接口目录、环境、AI 执行计划和执行记录。
/// </summary>
public sealed class TestPilotWorkspace
{
    internal List<SharedProfile> Profiles { get; set; } = [];

    internal TestPilotWorkspace WithEnvironment(TestPilotEnvironment environment)
    {
        var copy = (TestPilotWorkspace)MemberwiseClone();
        copy.Environments = Environments.Select(e => e.Id == environment.Id ? environment : e).ToList();
        return copy;
    }

    /// <summary>工作台只返回脱敏文件元数据和近期摘要。调用方在数据库会话内构造视图。</summary>
    internal TestPilotWorkspace DashboardView()
    {
        var view = this.PlanningView();
        view.EnvironmentRevision = RevisionHash.Environment(this);
        view.Plans = this.Plans.Select(p => p.WithoutFileContents()).ToList();
        view.Runs = this.Runs.Take(50).Select(r => r.Summary()).ToList();
        view.Executions = this.Executions.Select(e => e.Summary()).ToList();
        view.LatestResults = this.LatestResults;
        return view;
    }

    // 仅在工作区摘要返回环境版本，持久化状态保持 null。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EnvironmentRevision { get; set; }

    internal TestPilotWorkspace PlanningView(string? planId = null)
    {
        var view = (TestPilotWorkspace)MemberwiseClone();
        view.Runs = new();
        view.Executions = new();
        view.SuiteRuns = new();
        view.LatestResults = new();
        if (planId is not null) view.Plans = Plans.Where(p => p.Id == planId).ToList();
        return view;
    }

    /// <summary>工作区格式版本。</summary>
    public int Version { get; set; } = 1;
    /// <summary>最近一次更新时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>已导入的接口。</summary>
    public List<TestPilotOperation> Apis { get; set; } = new List<TestPilotOperation>();
    /// <summary>请求环境。</summary>
    public List<TestPilotEnvironment> Environments { get; set; } = new List<TestPilotEnvironment>();
    /// <summary>AI 生成或手工编辑的执行计划。</summary>
    public List<TestPilotPlan> Plans { get; set; } = new List<TestPilotPlan>();
    /// <summary>智能体的计划生成记录，保留未自动覆盖的场景，不替代外部用例库。</summary>
    public List<TestPilotGeneration> Generations { get; set; } = new();
    /// <summary>最近的执行记录。</summary>
    public List<TestPilotRun> Runs { get; set; } = new List<TestPilotRun>();
    /// <summary>每条计划的最近执行摘要，完整报告按原有历史保留策略处理。</summary>
    public List<TestPilotLatestResult> LatestResults { get; set; } = new();
    /// <summary>旧版本保存的测试集。网页临时批次只复用执行流程，不写入此集合。</summary>
    public List<TestPilotSuite> Suites { get; set; } = new();
    /// <summary>按批次保存的运行记录，各条目关联 Runs 中的单计划报告。</summary>
    public List<TestPilotSuiteRun> SuiteRuns { get; set; } = new();
    /// <summary>最近一次确认应用的扫描差异。只生成预览时不更新。</summary>
    public TestPilotScanChanges? LastScan { get; set; }
    /// <summary>任务启动与结束时保存的记录。查询实时进度还需读取 TestPilotExecutions 中的活动任务。</summary>
    public List<TestPilotExecution> Executions { get; set; } = new();
    /// <summary>OpenAPI components.schemas 的快照，供 AI 理解请求和响应模型。</summary>
    public JsonElement Schemas { get; set; } = JsonSerializer.SerializeToElement(new { });
    /// <summary>接口目录已初始化或已由用户主动清空，启动时无需导入默认文档。</summary>
    public bool ApiCatalogInitialized { get; set; }
    /// <summary>工作区所属项目的标识，后台任务据此将结果写回启动时的项目。</summary>
    public string ProjectId { get; set; } = "local";
}
