namespace TradingStudio.MarketData.Api;

/// <summary>Describes supported market-data schema versions and protocols.</summary>
public sealed record SchemaResponse(
    int CoreVersion,
    int ArchiveVersion,
    string[] EventKinds,
    string[] Resolutions,
    string[] TransportProtocols);
