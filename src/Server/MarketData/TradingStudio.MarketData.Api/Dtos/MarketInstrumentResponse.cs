namespace TradingStudio.MarketData.Api;

public sealed record MarketInstrumentResponse(
    long InstrumentId,
    string Market,
    string Exchange,
    string Product,
    string Symbol,
    string SecurityType,
    string Currency,
    DateOnly? Expiry,
    DateTimeOffset? ActiveFrom,
    DateTimeOffset? ActiveTo,
    DateTimeOffset UpdatedAt);
