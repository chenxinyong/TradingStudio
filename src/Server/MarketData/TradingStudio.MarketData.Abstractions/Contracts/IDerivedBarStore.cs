namespace TradingStudio.MarketData.Abstractions;

public interface IDerivedBarStore : IAsyncDisposable
{
    ValueTask ReplaceDerivedBarsAsync(
        InstrumentId instrument,
        BarResolution resolution,
        DateTimeOffset start,
        DateTimeOffset end,
        ReadOnlyMemory<MarketBar> bars,
        CancellationToken cancellationToken);

    IAsyncEnumerable<MarketBar> ReadDerivedBarsAsync(
        InstrumentId instrument,
        BarResolution resolution,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken);
}
