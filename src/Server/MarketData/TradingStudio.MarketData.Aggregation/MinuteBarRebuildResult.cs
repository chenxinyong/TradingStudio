namespace TradingStudio.MarketData.Aggregation;

public sealed record MinuteBarRebuildResult(
    int RawEventsRead,
    int DuplicateEventsSkipped,
    int BarsReplaced);
