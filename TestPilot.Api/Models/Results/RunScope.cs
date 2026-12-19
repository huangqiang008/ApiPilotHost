namespace TestPilot.Api.Models.Results;

public sealed record RunScope(string PlanRevision, string EnvironmentRevision, string? BatchId,
    int EnabledRows, List<string> SelectedIds, string Mode)
{
    public bool Partial => SelectedIds.Count < EnabledRows;
}
