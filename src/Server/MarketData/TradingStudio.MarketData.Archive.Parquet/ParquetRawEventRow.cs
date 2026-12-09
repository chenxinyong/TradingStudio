using Parquet.Serialization.Attributes;

namespace TradingStudio.MarketData.Archive.Parquet;

public sealed class ParquetRawEventRow
{
    public int InstrumentId { get; set; }

    public long Sequence { get; set; }

    [ParquetRequired]
    public string EventKind { get; set; } = string.Empty;

    [ParquetTimestamp(ParquetTimestampResolution.Milliseconds, true, true)]
    public DateTime ExchangeTimeUtc { get; set; }

    [ParquetTimestamp(ParquetTimestampResolution.Milliseconds, true, true)]
    public DateTime ReceiveTimeUtc { get; set; }

    [ParquetRequired]
    public string Source { get; set; } = string.Empty;

    public int Quality { get; set; }

    public int SchemaVersion { get; set; }

    [ParquetRequired]
    public string WriterVersion { get; set; } = string.Empty;

    [ParquetRequired]
    public string SourceAdapterVersion { get; set; } = string.Empty;

    [ParquetDecimal(28, 8)]
    public decimal? Price { get; set; }

    public long? Quantity { get; set; }

    public long? CumulativeVolume { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? CumulativeTurnover { get; set; }

    public string? TradeDirection { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? BidPrice { get; set; }

    public long? BidSize { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? AskPrice { get; set; }

    public long? AskSize { get; set; }

    public string? DepthSide { get; set; }

    public int? DepthLevel { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? DepthPrice { get; set; }

    public long? DepthSize { get; set; }

    public string? DepthOperation { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? OpenInterest { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? PreviousSettlement { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? UpperLimit { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? LowerLimit { get; set; }

    public string? TradingStatus { get; set; }
}
