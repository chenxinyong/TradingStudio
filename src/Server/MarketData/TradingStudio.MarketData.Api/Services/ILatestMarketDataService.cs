namespace TradingStudio.MarketData.Api;

/// <summary>盘中最新快照查询服务（读取 MarketPushService 进程内缓存）。</summary>
public interface ILatestMarketDataService
{
    ValueTask<MarketLatestTicksResponse> GetLatestAsync(
        string? instrumentIds,
        int depth,
        CancellationToken cancellationToken);
}
