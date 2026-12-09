namespace TradingStudio.MarketData.Abstractions;

public interface IMinuteBarStore : IAsyncDisposable
{
    ValueTask UpsertMinuteBarsAsync(
        ReadOnlyMemory<MarketBar> bars,
        CancellationToken cancellationToken);

    ValueTask ReplaceMinuteBarsAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        ReadOnlyMemory<MarketBar> bars,
        CancellationToken cancellationToken);

    IAsyncEnumerable<MarketBar> ReadMinuteBarsAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken);
}
