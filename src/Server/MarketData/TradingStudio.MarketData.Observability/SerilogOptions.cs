using Serilog.Events;

namespace TradingStudio.MarketData.Observability;

public sealed class SerilogOptions
{
    /// <summary>
    /// 日志根目录。相对路径按程序目录解析。
    /// </summary>
    public string Path { get; set; } = "logs";

    /// <summary>
    /// 每个日志文件保留的文件数量。
    /// </summary>
    public int RetentionDays { get; set; } = 14;

    /// <summary>
    /// 单个日志文件大小上限，超过后额外滚动一个文件。
    /// </summary>
    public long FileSizeLimitBytes { get; set; } = 100 * 1024 * 1024;

    /// <summary>
    /// 最低日志级别与按类别覆盖。
    /// </summary>
    public SerilogMinimumLevelOptions MinimumLevel { get; set; } = new();

    /// <summary>
    /// 注入到每条日志的属性，例如 Application、Environment。
    /// </summary>
    public Dictionary<string, string> Properties { get; set; } =
        new(StringComparer.Ordinal);
}

public sealed class SerilogMinimumLevelOptions
{
    public LogEventLevel Default { get; set; } = LogEventLevel.Information;

    public Dictionary<string, LogEventLevel> Override { get; set; } =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Microsoft"] = LogEventLevel.Warning,
            ["System"] = LogEventLevel.Warning
        };
}
