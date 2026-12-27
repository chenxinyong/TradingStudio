namespace TradingStudio.MarketData.Api;

/// <summary>
/// 统一历史查询 API 配置。LakeRoot 指向包含 ticks 分区与 catalog/coverage.json 的数据湖根目录。
/// </summary>
public sealed class HistoricalApiOptions
{
    public const string SectionName = "MarketDataApi";

    public string LakeRoot { get; set; } = @"C:\MarketData\lake";

    /// <summary>
    /// source=auto/history 时按此顺序选择每个交易日的数据源。
    /// </summary>
    public string[] SourcePriority { get; set; } = ["jinshuyuan", "live"];

    public int DefaultTickPageSize { get; set; } = 1000;

    public int MaxTickPageSize { get; set; } = 5000;

    public int MaxDepthFiveRangeDays { get; set; } = 1;

    public int MaxInstrumentsPerLatest { get; set; } = 200;

    public int MaxInstrumentsPerStream { get; set; } = 200;

    public int MaxTickRangeDays { get; set; } = 31;

    public int MaxBarsRangeDays { get; set; } = 31;

    public int MaxBarCount { get; set; } = 20_000;

    /// <summary>
    /// 交易日历目录（包含 YYYY.json）。相对路径相对于程序目录解析。
    /// </summary>
    public string CalendarPath { get; set; } = "calendars";

    public int MaxCalendarRangeDays { get; set; } = 800;

    public int QueryTimeoutSeconds { get; set; } = 20;
}
