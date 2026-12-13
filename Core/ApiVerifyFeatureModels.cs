using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

public sealed class ApiVerifyScanRequest { public string? SourcePath { get; set; } }

public sealed class ApiVerifyPoll
{
    public string Path { get; set; } = "";
    public new JsonNode? Equals { get; set; }
    public List<JsonNode?> FailureValues { get; set; } = new();
    public int IntervalMs { get; set; } = 1000;
    public int TimeoutMs { get; set; } = 30000;
    public int MaxAttempts { get; set; } = 60;
}

public sealed class ApiVerifyExecutionRequest
{
    public string Kind { get; set; } = "plan";
    public string TargetId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Revision { get; set; } = "";
    public List<string> PlanIds { get; set; } = new();
}

public sealed class ApiVerifyExecution
{
    public string Id { get; set; } = "execution_" + Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = "";
    public string Kind { get; set; } = "plan";
    public string TargetId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "running";
    public string? Error { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    public ApiVerifyRun? Run { get; set; }
    public ApiVerifySuiteRun? SuiteRun { get; set; }
}

public sealed class ApiVerifySuite
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> PlanIds { get; set; } = new();
}

public sealed class ApiVerifySuiteRun
{
    public string Id { get; set; } = "suite_run_" + Guid.NewGuid().ToString("N");
    public string SuiteId { get; set; } = "";
    public string Name { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Status { get; set; } = "running";
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    public List<ApiVerifySuiteItem> Items { get; set; } = new();
}

public sealed class ApiVerifySuiteItem
{
    public string PlanId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "queued";
    public string? RunId { get; set; }
    public List<string> Errors { get; set; } = new();
}
