namespace TradingStudio.MarketData.Core;

/// <summary>
/// Aligns market timestamps to the boundaries used by aggregation windows.
/// </summary>
public static class MarketTime
{
    public static DateTimeOffset FloorToMinute(DateTimeOffset value) =>
        new(
            value.Year,
            value.Month,
            value.Day,
            value.Hour,
            value.Minute,
            0,
            value.Offset);
}
