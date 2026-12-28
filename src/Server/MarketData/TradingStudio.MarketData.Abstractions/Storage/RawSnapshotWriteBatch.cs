namespace TradingStudio.MarketData.Abstractions;

/// <summary>
/// 一条可持久化的数据缺口记录（Stage 3 MD-02 最小契约）。
/// </summary>
public readonly record struct RawMarketDataGap(
    long? Sequence,
    InstrumentId? Instrument,
    string Stage,
    string Reason,
    DateTimeOffset DetectedAt,
    string? Details);

/// <summary>
/// 快照组批量写入请求：事件 + 缺口 + 连续 checkpoint 同事务提交。
/// </summary>
public sealed record RawSnapshotWriteBatch(
    IReadOnlyList<RawMarketDataRecord> Events,
    IReadOnlyList<RawMarketDataGap> Gaps,
    long CheckpointSequence);
