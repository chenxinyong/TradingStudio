using Parquet.Serialization.Attributes;

namespace TradingStudio.MarketData.Archive.Parquet;

/// <summary>
/// 统一历史/实时快照行，对应数据湖 ticks 分区的 HistoricalTickV1。
/// </summary>
public sealed class HistoricalTickRow
{
    public long InstrumentId { get; set; }

    [ParquetRequired]
    public string TradingDay { get; set; } = string.Empty;

    [ParquetRequired]
    public string BusinessDate { get; set; } = string.Empty;

    [ParquetRequired]
    public string Exchange { get; set; } = string.Empty;

    [ParquetRequired]
    public string Product { get; set; } = string.Empty;

    [ParquetRequired]
    public string Symbol { get; set; } = string.Empty;

    [ParquetRequired]
    public string SourceSymbol { get; set; } = string.Empty;

    [ParquetRequired]
    public string Source { get; set; } = string.Empty;

    public long Sequence { get; set; }

    [ParquetTimestamp(ParquetTimestampResolution.Milliseconds, true, true)]
    public DateTime ExchangeTimeUtc { get; set; }

    [ParquetTimestamp(ParquetTimestampResolution.Milliseconds, true, true)]
    public DateTime ReceiveTimeUtc { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? LastPrice { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? Open { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? High { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? Low { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? PrevClose { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? PrevSettlement { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? Settlement { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? UpperLimit { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? LowerLimit { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? AveragePrice { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? Turnover { get; set; }

    public long? Volume { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? OpenInterest { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? BidPrice1 { get; set; }

    public long? BidSize1 { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? BidPrice2 { get; set; }

    public long? BidSize2 { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? BidPrice3 { get; set; }

    public long? BidSize3 { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? BidPrice4 { get; set; }

    public long? BidSize4 { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? BidPrice5 { get; set; }

    public long? BidSize5 { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? AskPrice1 { get; set; }

    public long? AskSize1 { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? AskPrice2 { get; set; }

    public long? AskSize2 { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? AskPrice3 { get; set; }

    public long? AskSize3 { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? AskPrice4 { get; set; }

    public long? AskSize4 { get; set; }

    [ParquetDecimal(28, 8)]
    public decimal? AskPrice5 { get; set; }

    public long? AskSize5 { get; set; }

    public int QualityFlags { get; set; }

    public int SchemaVersion { get; set; } = 1;
}
