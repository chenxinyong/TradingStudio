using Parquet.Serialization.Attributes;

namespace TradingStudio.MarketData.Archive.Parquet;

public sealed class ParquetBarRow
{
    public int InstrumentId { get; set; }

    [ParquetRequired]
    public string Resolution { get; set; } = string.Empty;

    [ParquetRequired]
    public string TradingDay { get; set; } = string.Empty;

    public string? SessionId { get; set; }

    [ParquetTimestamp(ParquetTimestampResolution.Milliseconds, true, true)]
    public DateTime StartTimeUtc { get; set; }

    [ParquetTimestamp(ParquetTimestampResolution.Milliseconds, true, true)]
    public DateTime EndTimeUtc { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal Open { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal High { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal Low { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal Close { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal Volume { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal QuoteVolume { get; set; }

    public long TradeCount { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? OpenInterest { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? SettlementPrice { get; set; }

    public bool IsComplete { get; set; }

    public bool IsRegularSession { get; set; }

    public bool HasGap { get; set; }

    public int Revision { get; set; }

    public int Quality { get; set; }

    public int SchemaVersion { get; set; }
}
