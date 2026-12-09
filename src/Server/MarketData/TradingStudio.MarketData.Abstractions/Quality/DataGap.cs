namespace TradingStudio.MarketData.Abstractions;

public sealed record DataGap(
    InstrumentId Instrument,
    DateTimeOffset Start,
    DateTimeOffset End,
    string Reason,
    bool IsResolved);
