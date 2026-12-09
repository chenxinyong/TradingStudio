namespace TradingStudio.MarketData.Abstractions;

public readonly record struct TradeEvent(
    decimal Price,
    long Quantity,
    long? CumulativeVolume,
    decimal? CumulativeTurnover,
    TradeDirection Direction);
