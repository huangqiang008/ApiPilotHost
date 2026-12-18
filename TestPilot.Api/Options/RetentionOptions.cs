namespace TestPilot.Api.Options;

public sealed record RetentionOptions(int PassedDetailDays, int FailedDetailDays, int SummaryDays, int DetailQuotaMiB)
{
    internal static RetentionOptions Load(IConfiguration configuration) => new(
        OptionReader.Read(configuration, "Database:PassedDetailDays", 7, 1, 36500),
        OptionReader.Read(configuration, "Database:FailedDetailDays", 30, 1, 36500),
        OptionReader.Read(configuration, "Database:SummaryDays", 180, 1, 36500),
        OptionReader.Read(configuration, "Database:DetailQuotaMiB", 2048, 1, 1000000));
}
