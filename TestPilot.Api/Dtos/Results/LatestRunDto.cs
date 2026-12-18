namespace TestPilot.Api.Dtos.Results;

public sealed record LatestRunDto(string Id, bool Passed, string Status, long ElapsedMs, DateTimeOffset StartedAt, bool Stale);
