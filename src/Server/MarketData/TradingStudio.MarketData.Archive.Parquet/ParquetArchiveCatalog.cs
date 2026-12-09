namespace TradingStudio.MarketData.Archive.Parquet;

public sealed record ParquetArchiveCatalog(
    int CatalogVersion,
    DateTimeOffset UpdatedAt,
    List<ParquetArchiveEntry> Entries);
