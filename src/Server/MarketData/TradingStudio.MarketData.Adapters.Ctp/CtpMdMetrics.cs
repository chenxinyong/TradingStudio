namespace TradingStudio.MarketData.Adapters.Ctp;

public readonly record struct CtpMdMetrics(
    long Received,
    long Queued,
    long Dropped,
    long Normalized,
    long Rejected,
    int QueueDepth,
    DateTimeOffset? LastReceivedTime)
{
    public int PeakQueueDepth { get; init; }

    public DateTimeOffset? LastDroppedTime { get; init; }
}
