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

    /// <summary>
    /// 批量订阅并返回未确认的合约。默认实现保持旧的“全部成功或抛异常”语义。
    /// </summary>
    async ValueTask<IReadOnlyList<string>> SubscribeManyWithResultAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken)
    {
        await SubscribeManyAsync(instrumentIds, cancellationToken);
        return Array.Empty<string>();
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
