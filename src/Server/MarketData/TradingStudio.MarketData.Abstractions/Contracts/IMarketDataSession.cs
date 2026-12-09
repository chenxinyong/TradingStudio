namespace TradingStudio.MarketData.Abstractions;

public interface IMarketDataSession : IAsyncDisposable
{
    ValueTask ConnectAsync(CancellationToken cancellationToken);

    ValueTask SubscribeAsync(string instrumentId, CancellationToken cancellationToken);

    ValueTask UnsubscribeAsync(
        string instrumentId,
        CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    async ValueTask SubscribeManyAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken)
    {
        foreach (var instrumentId in instrumentIds)
        {
            await SubscribeAsync(instrumentId, cancellationToken);
        }
    }

    async ValueTask UnsubscribeManyAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken)
    {
        foreach (var instrumentId in instrumentIds)
        {
            await UnsubscribeAsync(instrumentId, cancellationToken);
        }
    }

    IAsyncEnumerable<MarketDataEnvelope> ReadAsync(CancellationToken cancellationToken);
}
