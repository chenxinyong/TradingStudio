namespace TradingStudio.MarketData.Api;

public sealed record ApiOptions
{
    public const string SectionName = "MarketData";

    public string DatabasePath { get; init; } = "data\\market-data.duckdb";

    public string ArchivePath { get; init; } = "archive";
}
