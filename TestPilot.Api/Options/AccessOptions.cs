namespace TestPilot.Api.Options;

public sealed record AccessOptions(int SessionHours, int LoginAttemptsPerMinute)
{
    internal static AccessOptions Load(IConfiguration configuration) => new(
        OptionReader.Read(configuration, "Access:SessionHours", 8, 1, 168),
        OptionReader.Read(configuration, "Access:LoginAttemptsPerMinute", 5, 1, 1000));
}
