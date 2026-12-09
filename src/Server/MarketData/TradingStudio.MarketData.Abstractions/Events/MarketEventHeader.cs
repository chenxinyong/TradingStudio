namespace TradingStudio.MarketData.Abstractions;

public readonly record struct MarketEventHeader(
    InstrumentId Instrument,
    DateTimeOffset ExchangeTime,
    DateTimeOffset ReceiveTime,
    long Sequence,
    MarketEventKind Kind,
    string Source,
    DataQuality Quality);
