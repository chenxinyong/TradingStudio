namespace TradingStudio.MarketData.Archive.Parquet;

public sealed record ParquetArchiveEntry(
    string RelativePath,
    string DataSet,
    int InstrumentId,
    DateOnly TradingDay,
    string? Resolution,
    long RowCount,
    long ByteCount,
    string Sha256,
    int SchemaVersion,
    string WriterVersion,
    string SourceAdapterVersion);
