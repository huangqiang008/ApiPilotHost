namespace TestPilot.Api.Dtos.ApiCatalog;

public sealed record ApiSummaryDto(string Id, string Name, string Method, string Path, string Group, string Description);
