namespace TradingStudio.MarketData.Abstractions;

public readonly record struct InstrumentKey(
    string Market,
    string Exchange,
    string Product,
    string Symbol,
    SecurityType SecurityType,
    string Currency,
    DateOnly? Expiry);
