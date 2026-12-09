namespace TradingStudio.MarketData.Abstractions;

public interface IMarketDataAdapter
{
    string AdapterId { get; }

    ValueTask ConnectAsync(CancellationToken cancellationToken);

    ValueTask SubscribeAsync(
        IReadOnlyList<InstrumentKey> instruments,
        CancellationToken cancellationToken);

    ValueTask UnsubscribeAsync(
        IReadOnlyList<InstrumentKey> instruments,
        CancellationToken cancellationToken);

    IAsyncEnumerable<MarketDataEnvelope> ReadAsync(CancellationToken cancellationToken);
}
