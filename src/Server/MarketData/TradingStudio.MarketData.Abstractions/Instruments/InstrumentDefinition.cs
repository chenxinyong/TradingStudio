namespace TradingStudio.MarketData.Abstractions;

public sealed record InstrumentDefinition(
    InstrumentId Id,
    InstrumentKey Key,
    decimal PriceTick,
    decimal ContractMultiplier,
    long LotSize,
    DateTimeOffset? ActiveFrom,
    DateTimeOffset? ActiveTo,
    TradingSession[] TradingSessions);
