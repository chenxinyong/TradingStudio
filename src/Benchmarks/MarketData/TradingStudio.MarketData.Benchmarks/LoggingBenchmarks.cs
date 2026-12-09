using Microsoft.Extensions.Logging;

namespace TradingStudio.MarketData.Benchmarks;

/// <summary>
/// Tick 热路径的日志门禁：生产配置为 Information，Debug 日志应直接走
/// IsEnabled=false 分支，不产生字符串格式化和分配。
/// </summary>
internal static partial class LoggingBenchmarks
{
    [LoggerMessage(
        EventId = 9001,
        Level = LogLevel.Debug,
        Message = "tick {Index} price={Price}")]
    public static partial void Tick(ILogger logger, int index, double price);
}
