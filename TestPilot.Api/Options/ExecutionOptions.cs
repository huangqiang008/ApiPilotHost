namespace TestPilot.Api.Options;

public sealed record ExecutionOptions(int RequestTimeoutSeconds, int MaxConcurrentTasks, int HistoryRetentionCount)
{
    internal static ExecutionOptions Load(IConfiguration configuration) => new(
        OptionReader.Read(configuration, "Execution:RequestTimeoutSeconds", 60, 1, 3600),
        OptionReader.Read(configuration, "Execution:MaxConcurrentTasks", 4, 1, 64),
        OptionReader.Read(configuration, "Execution:HistoryRetentionCount", 100, 1, 10000));
}
