namespace TradingStudio.MarketData.Abstractions;

/// <summary>
/// 统一数据湖 Tick 快照的 <c>QualityFlags</c> 位定义。
/// 历史导入与实时归档共用同一套位语义；0 表示无异常。
/// </summary>
[Flags]
public enum TickQualityFlags
{
    None = 0,
    Auction = 1 << 0,
    AfterClose = 1 << 1,
    LastPriceZero = 1 << 2,
    CrossedBook = 1 << 3,
    EmptyDepth = 1 << 4,
    VolumeRollback = 1 << 5,
    TurnoverRollback = 1 << 6,
    TimeOutOfOrder = 1 << 7,
    OhlcInconsistent = 1 << 8,
    PriceOutOfLimit = 1 << 9,
    NegativeQuantity = 1 << 10,
    InvalidBusinessDate = 1 << 11,
    SourcePartial = 1 << 16,
    SourceRecovered = 1 << 17,
    SourceCorrected = 1 << 18
}
