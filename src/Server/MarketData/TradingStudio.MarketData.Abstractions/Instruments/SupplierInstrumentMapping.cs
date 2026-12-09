namespace TradingStudio.MarketData.Abstractions;

public readonly record struct SupplierInstrumentMapping(
    string Source,
    string Exchange,
    string Symbol,
    InstrumentId Instrument);
