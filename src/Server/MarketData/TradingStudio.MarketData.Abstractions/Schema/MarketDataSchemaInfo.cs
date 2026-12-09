namespace TradingStudio.MarketData.Abstractions;

public sealed record MarketDataSchemaInfo(
    int CoreVersion,
    int ArchiveVersion,
    string[] EventKinds,
    string[] Resolutions,
    string[] TransportProtocols);
