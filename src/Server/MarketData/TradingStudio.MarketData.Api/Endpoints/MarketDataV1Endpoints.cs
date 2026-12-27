using TradingStudio.MarketData.Api.Security;
using Microsoft.AspNetCore.Http.HttpResults;

namespace TradingStudio.MarketData.Api;

public static class MarketDataV1Endpoints
{
    public static WebApplication MapMarketDataV1Endpoints(this WebApplication app)
    {
        app.MapGet(
                "/api/v1/calendar",
                async Task<Ok<TradingCalendarResponse>> (
                    DateOnly? from,
                    DateOnly? to,
                    IHistoricalMarketDataQueryService service,
                    CancellationToken cancellationToken) =>
                    TypedResults.Ok(
                        await service.GetCalendarAsync(
                            from,
                            to,
                            cancellationToken)))
            .WithName("GetMarketDataCalendar")
            .WithSummary("Get trading calendar and night-session closures")
            .WithDescription(
                "Returns trading days and night-session closed dates from the loaded reference calendar.")
            .Produces<TradingCalendarResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/v1/capabilities",
                async Task<Ok<CapabilitiesResponse>> (
                    IHistoricalMarketDataQueryService service,
                    CancellationToken cancellationToken) =>
                    TypedResults.Ok(
                        await service.GetCapabilitiesAsync(cancellationToken)))
            .WithName("GetMarketDataCapabilities")
            .WithSummary("Get historical market-data capabilities")
            .WithDescription(
                "Returns available sources, trading-day ranges, resolutions, and query limits.")
            .Produces<CapabilitiesResponse>(StatusCodes.Status200OK)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/v1/instruments",
                async Task<Ok<IReadOnlyList<MarketInstrumentV1Response>>> (
                    DateOnly? tradingDay,
                    string? source,
                    string? exchange,
                    string? product,
                    string? symbol,
                    IHistoricalMarketDataQueryService service,
                    CancellationToken cancellationToken) =>
                    TypedResults.Ok(
                        await service.GetInstrumentsAsync(
                            tradingDay,
                            source,
                            exchange,
                            product,
                            symbol,
                            cancellationToken)))
            .WithName("GetHistoricalInstruments")
            .WithSummary("List historical instruments for a trading day")
            .WithDescription(
                "Returns instruments present in the unified tick lake for the requested or latest trading day.")
            .Produces<IReadOnlyList<MarketInstrumentV1Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/v1/coverage",
                async Task<Ok<CoverageResponse>> (
                    DateOnly? from,
                    DateOnly? to,
                    string? source,
                    long? instrumentId,
                    string? exchange,
                    string? symbol,
                    IHistoricalMarketDataQueryService service,
                    CancellationToken cancellationToken) =>
                    TypedResults.Ok(
                        await service.GetCoverageAsync(
                            from,
                            to,
                            source,
                            instrumentId,
                            exchange,
                            symbol,
                            cancellationToken)))
            .WithName("GetMarketDataCoverage")
            .WithSummary("Query trading-day coverage from the unified lake")
            .WithDescription(
                "Returns catalog-level coverage by trading day, or per-instrument coverage when an instrument is provided.")
            .Produces<CoverageResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/v1/ticks",
                async Task<Ok<MarketTickPageResponse>> (
                    long? instrumentId,
                    string? exchange,
                    string? symbol,
                    DateOnly? tradingDay,
                    DateTimeOffset? from,
                    DateTimeOffset? to,
                    string? source,
                    int? depth,
                    int? limit,
                    string? cursor,
                    string? order,
                    int? excludeQualityFlags,
                    IHistoricalMarketDataQueryService service,
                    CancellationToken cancellationToken) =>
                    TypedResults.Ok(
                        await service.GetTicksAsync(
                            instrumentId,
                            exchange,
                            symbol,
                            tradingDay,
                            from,
                            to,
                            source,
                            depth ?? 1,
                            limit,
                            cursor,
                            order,
                            excludeQualityFlags,
                            cancellationToken)))
            .WithName("GetHistoricalTicks")
            .WithSummary("Query historical tick snapshots with cursor pagination")
            .WithDescription(
                "Reads tick snapshots from the unified Parquet lake by trading day or half-open exchange-time range. " +
                "Optional excludeQualityFlags is a TickQualityFlags bitmask; rows with any matching bit are excluded.")
            .Produces<MarketTickPageResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/v1/ticks/latest",
                async Task<Ok<MarketLatestTicksResponse>> (
                    string? instrumentIds,
                    int? depth,
                    ILatestMarketDataService service,
                    CancellationToken cancellationToken) =>
                    TypedResults.Ok(
                        await service.GetLatestAsync(
                            instrumentIds,
                            depth ?? 1,
                            cancellationToken)))
            .WithName("GetLatestMarketTicks")
            .WithSummary("Get latest in-memory tick snapshots for instruments")
            .WithDescription(
                "Reads the process-internal live snapshot cache; returns 409 data_not_ready when no live ticks are available.")
            .Produces<MarketLatestTicksResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/v1/bars",
                async Task<Ok<MarketBarV1ListResponse>> (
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
                    IHistoricalMarketDataQueryService service,
                    CancellationToken cancellationToken) =>
                    TypedResults.Ok(
                        await service.GetBarsAsync(
                            instrumentId,
                            exchange,
                            symbol,
                            tradingDay,
                            from,
                            to,
                            resolution,
                            source,
                            limit,
                            excludeQualityFlags,
                            cancellationToken)))
            .WithName("GetHistoricalBarsV1")
            .WithSummary("Query historical bars derived from unified lake ticks")
            .WithDescription(
                "Aggregates tick snapshots into one-minute or intraday bars for one trading day or a bounded range. " +
                "Optional excludeQualityFlags excludes ticks with matching TickQualityFlags bits before aggregation.")
            .Produces<MarketBarV1ListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(ApiKeyPolicies.Read);

        return app;
    }
}
