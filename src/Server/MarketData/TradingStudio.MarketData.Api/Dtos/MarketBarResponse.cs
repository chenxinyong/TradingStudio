namespace TradingStudio.MarketData.Api;

/// <summary>Represents one immutable historical market bar.</summary>
public sealed record MarketBarResponse(
    int InstrumentId,
    string Resolution,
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
    string Quality,
    int SchemaVersion);
