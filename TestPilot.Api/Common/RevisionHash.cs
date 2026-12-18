using System.Text.Json;
using System.Security.Cryptography;

namespace TestPilot.Api.Common;

internal static class RevisionHash
{
    internal static string Plan(TestPilotPlan plan) => Compute(plan);
    internal static string Environment(TestPilotWorkspace workspace) => Compute(workspace.Environments);

    private static string Compute<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, ContractJson.Options)));
}
