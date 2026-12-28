namespace TradingStudio.MarketData.Storage;

public readonly record struct RawMarketDataWriterMetrics(
    long Enqueued,
    long Written,
    long Dropped,
    long Batches,
    int QueueDepth,
    Exception? Failure)
{
    public int PeakQueueDepth { get; init; }

    public long FailedBatches { get; init; }

    public double LastCommitMilliseconds { get; init; }

    public double TotalCommitMilliseconds { get; init; }

    public DateTimeOffset? LastCommitAt { get; init; }
}
