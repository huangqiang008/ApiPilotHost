namespace TestPilot.Api.Models.Results;

public sealed record CoverageMetric(int Hit, int Total);
public sealed record CoverageBranch(string Id, int Path, int Hits);
public sealed record CoverageLine(string Module, string Class, string Method, string File, int Line, int Hits,
    List<CoverageBranch> Branches, string? Source, string? SourceError);
public sealed record CoverageDetails(string Raw, List<CoverageLine> Lines);
public sealed record CoverageBuild(string BaseUrl, string SourceRevision, string DataBaseline,
    string Tool, string Rules, Dictionary<string, string> Hashes, string Fingerprint);
public sealed class BatchCoverage
{
    public string Status { get; set; } = "not_collected";
    public string? Diagnostic { get; set; }
    public CoverageBuild? Build { get; set; }
    public CoverageMetric? Branches { get; set; }
    public CoverageMetric? Lines { get; set; }
    public CoverageMetric? Methods { get; set; }
    public string DetailState { get; set; } = "none";
    public int ExcludedPlans { get; set; }
    public int UngroupedPlans { get; set; }
    public int TotalApis { get; set; }
    public HashSet<string> CalledApis { get; set; } = [];
    public HashSet<string> PassedApis { get; set; } = [];
    public List<string> Excluded { get; set; } = [];
    public List<string> Unready { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public CoverageDetails? Details { get; set; }
}
