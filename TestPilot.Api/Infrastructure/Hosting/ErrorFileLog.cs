using System.Text.RegularExpressions;
using Serilog;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace TestPilot.Api.Infrastructure.Hosting;

internal sealed partial class ErrorFileLog : ITextFormatter
{
    public static Serilog.Core.Logger Create()
    {
        var root = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR") ??
                   Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        var path = Path.Combine(string.IsNullOrWhiteSpace(root) ? AppContext.BaseDirectory : root,
            "logs", "error-.log");
        return new LoggerConfiguration()
            .MinimumLevel.Error()
            .Enrich.FromLogContext()
            .WriteTo.File(new ErrorFileLog(), path, rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: 10 * 1024 * 1024, rollOnFileSizeLimit: true,
                retainedFileCountLimit: 30, shared: true)
            .CreateLogger();
    }

    private readonly MessageTemplateTextFormatter formatter = new(
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {PlanId} {RunId} {Message}{NewLine}{Exception}");

    // 驱动和框架异常可能包含连接串或认证信息。遮盖该行余下内容，保留后续堆栈。
    [GeneratedRegex("""(?i)(?:connectionstring|server|host|data source|user id|uid|password|passwd|pwd|secret|token|authorization|cookie|api[-_]?key)["']?\s*[:=][^\r\n]*|\bbearer [^\r\n]*""", RegexOptions.CultureInvariant)]
    private static partial Regex Credentials();

    public void Format(LogEvent logEvent, TextWriter output)
    {
        using var buffer = new StringWriter();
        formatter.Format(logEvent, buffer);
        output.Write(Credentials().Replace(buffer.ToString(), "***"));
    }
}
