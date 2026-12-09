namespace TradingStudio.MarketData.Api;

public interface IMarketDataArchiveService
{
    ValueTask<MarketBarListResponse> GetBarsAsync(
        int instrumentId,
        DateOnly tradingDay,
        string resolution,
        CancellationToken cancellationToken);
}
