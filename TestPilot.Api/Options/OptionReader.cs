namespace TestPilot.Api.Options;

internal static class OptionReader
{
    /// <summary>仅在配置键缺失时使用默认值。显式提供的空值、非整数或越界值会阻止启动，方便定位配置错误。</summary>
    internal static int Read(IConfiguration configuration, string key, int fallback, int minimum, int maximum)
    {
        var text = configuration[key];
        if (text is null) return fallback;
        if (!int.TryParse(text, out var value) || value < minimum || value > maximum)
            throw new ArgumentException($"{key}须为{minimum}–{maximum}之间的整数。");
        return value;
    }
}
