namespace TradingStudio.MarketData.Abstractions;

public readonly record struct MarketEventHeader(
    InstrumentId Instrument,
    DateTimeOffset ExchangeTime,
    DateTimeOffset ReceiveTime,
    long Sequence,
    MarketEventKind Kind,
    string Source,
    DataQuality Quality)
{
    /// <summary>事件在快照事件组中的 0 基序号；旧数据为 0。</summary>
    public int EventIndex { get; init; }

    /// <summary>快照事件组总事件数；0 表示遗留单事件/未知。</summary>
    public int EventCount { get; init; }
}
