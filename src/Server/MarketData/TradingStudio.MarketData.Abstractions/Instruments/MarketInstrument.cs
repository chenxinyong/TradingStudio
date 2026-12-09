namespace TradingStudio.MarketData.Abstractions;

/// <summary>
/// 对外查询使用的合约映射（InstrumentId 与交易所合约代码）。
/// </summary>
public sealed record MarketInstrument(
    InstrumentId Id,
    string Market,
    string Exchange,
    string Product,
    string Symbol,
    SecurityType SecurityType,
    string Currency,
    DateOnly? Expiry,
    DateTimeOffset? ActiveFrom,
    DateTimeOffset? ActiveTo,
    DateTimeOffset UpdatedAt);
