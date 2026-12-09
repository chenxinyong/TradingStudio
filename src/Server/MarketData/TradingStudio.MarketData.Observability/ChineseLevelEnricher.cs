using Serilog.Core;
using Serilog.Events;

namespace TradingStudio.MarketData.Observability;

/// <summary>
/// 为日志事件增加中文级别属性，供输出模板使用。
/// </summary>
public sealed class ChineseLevelEnricher : ILogEventEnricher
{
    public void Enrich(
        LogEvent logEvent,
        ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);
        logEvent.AddPropertyIfAbsent(
            propertyFactory.CreateProperty(
                "LevelZh",
                LevelName(logEvent.Level)));
    }

    public static string LevelName(LogEventLevel level) =>
        level switch
        {
            LogEventLevel.Verbose => "跟踪",
            LogEventLevel.Debug => "调试",
            LogEventLevel.Information => "信息",
            LogEventLevel.Warning => "警告",
            LogEventLevel.Error => "错误",
            LogEventLevel.Fatal => "严重",
            _ => level.ToString()
        };
}
