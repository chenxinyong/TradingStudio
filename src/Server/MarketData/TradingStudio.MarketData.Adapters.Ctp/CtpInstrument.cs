namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed record CtpInstrument(
    string InstrumentId,
    string ExchangeId,
    bool IsTrading,
    string ProductClass,
    decimal PriceTick,
    int VolumeMultiple,
    DateOnly? Expiry);
