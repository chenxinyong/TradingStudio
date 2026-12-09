namespace TradingStudio.MarketData.Api.Push;

public sealed class MarketPushOptions
{
    public const string SectionName = "MarketPush";

    /// <summary>刷新循环检查间隔，毫秒。</summary>
    public int FlushTickMilliseconds { get; set; } = 25;

    /// <summary>Latest 模式批量间隔，毫秒。</summary>
    public int LatestBatchIntervalMilliseconds { get; set; } = 100;

    /// <summary>Raw 模式批量间隔，毫秒。</summary>
    public int RawBatchIntervalMilliseconds { get; set; } = 50;

    /// <summary>单批最大记录数。</summary>
    public int MaxBatchSize { get; set; } = 256;

    /// <summary>每客户端出站队列的批次数。</summary>
    public int OutboundQueueBatches { get; set; } = 16;

    /// <summary>单连接最多订阅的合约数。</summary>
    public int MaxInstrumentsPerSubscription { get; set; } = 200;

    /// <summary>Raw 模式每客户端最多缓存的 Tick 数。</summary>
    public int MaxRawQueueLength { get; set; } = 2_000;

    /// <summary>等待 Trade/Quote/State 合并为一条快照的时间，毫秒。</summary>
    public int SnapshotMergeWindowMilliseconds { get; set; } = 20;
}
