namespace TradingStudio.MarketData.Abstractions;

public interface IRawMarketDataStore : IAsyncDisposable
{
    ValueTask OpenAsync(CancellationToken cancellationToken);

    ValueTask WriteRawBatchAsync(
        ReadOnlyMemory<RawMarketDataRecord> events,
        CancellationToken cancellationToken);

    IAsyncEnumerable<RawMarketDataRecord> ReplayAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken);

    ValueTask<long?> GetCheckpointAsync(CancellationToken cancellationToken);

    ValueTask CheckpointAsync(CancellationToken cancellationToken);
}
