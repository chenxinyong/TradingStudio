namespace TradingStudio.MarketData.Abstractions;

public readonly record struct MarketBar(
    InstrumentId Instrument,
    BarResolution Resolution,
    DateOnly TradingDay,
    string? SessionId,
    DateTimeOffset Start,
    DateTimeOffset End,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal Volume,
    decimal QuoteVolume,
    long TradeCount,
    decimal? OpenInterest,
    decimal? SettlementPrice,
    bool IsComplete,
    bool IsRegularSession,
    bool HasGap,
    int Revision,
    DataQuality Quality,
    int SchemaVersion);
