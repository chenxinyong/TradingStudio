using System.Runtime.CompilerServices;
using TradingStudio.MarketData.Api.Push;
using TradingStudio.MarketData.Api.Security;
using TradingStudio.MarketData.Consumer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace TradingStudio.MarketData.Api.Hubs;

/// <summary>
/// SignalR 行情批量流。每个连接输出 MarketPushBatch，由 MarketPushService
/// 统一完成快照合并、最新值合并和慢客户端隔离。
/// </summary>
[Authorize(Policy = ApiKeyPolicies.Stream)]
public sealed class MarketDataHub : Hub
{
    private readonly MarketPushService _pushService;

    public MarketDataHub(MarketPushService pushService)
    {
        _pushService = pushService ??
            throw new ArgumentNullException(nameof(pushService));
    }

    public async IAsyncEnumerable<MarketPushBatch> Stream(
        MarketSubscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            Context.ConnectionAborted);

        MarketPushStream stream;
        try
        {
            stream = _pushService.Subscribe(subscription, linked.Token);
        }
        catch (Exception exception)
            when (exception is ArgumentException or InvalidOperationException)
        {
            throw new HubException(exception.Message);
        }

        await using (stream)
        {
            await foreach (var batch in stream.WithCancellation(linked.Token))
            {
                yield return batch;
            }
        }
    }
}
