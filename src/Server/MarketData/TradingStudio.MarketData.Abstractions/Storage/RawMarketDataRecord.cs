namespace TradingStudio.MarketData.Abstractions;

public readonly record struct RawMarketDataRecord(
    MarketDataEnvelope Event,
    int SchemaVersion,
    string WriterVersion,
    string SourceAdapterVersion);
