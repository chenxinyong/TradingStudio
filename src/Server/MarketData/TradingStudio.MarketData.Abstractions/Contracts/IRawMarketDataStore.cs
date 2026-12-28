namespace TradingStudio.MarketData.Abstractions;

public interface IRawMarketDataStore : IAsyncDisposable
{
    ValueTask OpenAsync(CancellationToken cancellationToken);

    ValueTask WriteRawBatchAsync(
        ReadOnlyMemory<RawMarketDataRecord> events,
        CancellationToken cancellationToken);

    /// <summary>
    /// 写入完整快照批次（事件 + 缺口 + 连续 checkpoint）。默认实现回退到旧批量写入。
    /// </summary>
    async ValueTask WriteSnapshotBatchAsync(
        RawSnapshotWriteBatch batch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Events.Count > 0)
        {
            await WriteRawBatchAsync(
                batch.Events.ToArray(),
                cancellationToken);
        }
    }

    IAsyncEnumerable<RawMarketDataRecord> ReplayAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken);

    ValueTask<long?> GetCheckpointAsync(CancellationToken cancellationToken);

    ValueTask CheckpointAsync(CancellationToken cancellationToken);
}
