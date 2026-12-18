namespace TestPilot.Api.Dtos.ApiCatalog;

public sealed record ApiPageDto(int Total, int Offset, int Limit, IEnumerable<ApiSummaryDto> Apis);
