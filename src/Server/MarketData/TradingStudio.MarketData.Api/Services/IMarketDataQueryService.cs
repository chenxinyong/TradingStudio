namespace TradingStudio.MarketData.Api;

public interface IMarketDataQueryService
{
    ValueTask<MarketBarListResponse> GetBarsAsync(
        int instrumentId,
        string resolution,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken);
}
