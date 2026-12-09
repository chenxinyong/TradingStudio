namespace TradingStudio.MarketData.Storage;

public readonly record struct RawMarketDataWriterMetrics(
    long Enqueued,
    long Written,
    long Dropped,
    long Batches,
    int QueueDepth,
    Exception? Failure);
