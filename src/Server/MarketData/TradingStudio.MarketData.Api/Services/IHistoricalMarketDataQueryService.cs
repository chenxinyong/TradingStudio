namespace TradingStudio.MarketData.Api;

public interface IHistoricalMarketDataQueryService
{
    ValueTask<TradingCalendarResponse> GetCalendarAsync(
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken);

    ValueTask<CapabilitiesResponse> GetCapabilitiesAsync(
        CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<MarketInstrumentV1Response>> GetInstrumentsAsync(
        DateOnly? tradingDay,
        string? source,
        string? exchange,
        string? product,
        string? symbol,
        CancellationToken cancellationToken);

    ValueTask<CoverageResponse> GetCoverageAsync(
        DateOnly? from,
        DateOnly? to,
        string? source,
        long? instrumentId,
        string? exchange,
        string? symbol,
        CancellationToken cancellationToken);

    ValueTask<MarketTickPageResponse> GetTicksAsync(
        long? instrumentId,
        string? exchange,
        string? symbol,
        DateOnly? tradingDay,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? source,
        int depth,
        int? limit,
        string? cursor,
        string? order,
        int? excludeQualityFlags,
        CancellationToken cancellationToken);

    ValueTask<MarketBarV1ListResponse> GetBarsAsync(
        long? instrumentId,
        string? exchange,
        string? symbol,
        DateOnly? tradingDay,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? resolution,
        string? source,
        int? limit,
        int? excludeQualityFlags,
        CancellationToken cancellationToken);
}
