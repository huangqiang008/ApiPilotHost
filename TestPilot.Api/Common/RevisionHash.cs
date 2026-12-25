using System.Text.Json;
using System.Security.Cryptography;

namespace TestPilot.Api.Common;

internal static class RevisionHash
{
    internal static string Project(string id, string name, string? sourcePath) => Compute(new { id, name, sourcePath });
    internal static string Plan(string projectId, TestPilotPlan plan) => Compute(new { projectId, plan });
    internal static string Environment(TestPilotWorkspace workspace) => Compute(new { workspace.ProjectId, workspace.Environments });
    internal static string Identity(TestPilotWorkspace workspace, TestPilotEnvironment environment, TestPilotPlan plan) =>
        Compute(new { workspace.ProjectId, environment, plan.Id, plan.Profile, roles = plan.Steps.Select(s => new { s.Id, s.ApiId, s.AuthRole }), plan.Design?.PendingConfirmations });

    private static string Compute<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, ContractJson.Options)));
}
