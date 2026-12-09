namespace TradingStudio.MarketData.Abstractions;

public interface IMarketDataStore
{
    ValueTask WriteRawAsync(
        ReadOnlyMemory<MarketDataEnvelope> events,
        CancellationToken cancellationToken);

    ValueTask UpsertBarsAsync(
        ReadOnlyMemory<MarketBar> bars,
        CancellationToken cancellationToken);

    IAsyncEnumerable<MarketBar> ReadBarsAsync(
        InstrumentKey instrument,
        BarResolution resolution,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken);
}
