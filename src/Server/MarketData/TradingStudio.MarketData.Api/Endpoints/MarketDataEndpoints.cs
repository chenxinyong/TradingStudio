using TradingStudio.MarketData.Api.Security;
using TradingStudio.MarketData.Consumer;
using Microsoft.AspNetCore.Http.HttpResults;

namespace TradingStudio.MarketData.Api;

public static class MarketDataEndpoints
{
    public static WebApplication MapMarketDataEndpoints(this WebApplication app)
    {
        app.MapGet(
                "/api/schema",
                async Task<Ok<SchemaResponse>> (
                    IMarketDataConsumer consumer,
                    CancellationToken cancellationToken) =>
                {
                    var schema = await consumer.GetSchemaAsync(cancellationToken);
                    return TypedResults.Ok(new SchemaResponse(
                        schema.CoreVersion,
                        schema.ArchiveVersion,
                        schema.EventKinds,
                        schema.Resolutions,
                        schema.TransportProtocols));
                })
            .WithName("GetMarketDataSchema")
            .WithSummary("Get market-data schema metadata")
            .WithDescription(
                "Returns supported event kinds, resolutions, schema versions, and transports.")
            .Produces<SchemaResponse>(StatusCodes.Status200OK)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/instruments",
                async Task<Ok<IReadOnlyList<MarketInstrumentResponse>>> (
                    string? exchange,
                    string? product,
                    string? symbol,
                    IMarketDataConsumer consumer,
                    CancellationToken cancellationToken) =>
                {
                    var instruments = await consumer.GetInstrumentsAsync(
                        exchange,
                        product,
                        symbol,
                        cancellationToken);
                    return TypedResults.Ok<IReadOnlyList<MarketInstrumentResponse>>(
                        instruments
                            .Select(instrument => new MarketInstrumentResponse(
                                instrument.Id.Value,
                                instrument.Market,
                                instrument.Exchange,
                                instrument.Product,
                                instrument.Symbol,
                                instrument.SecurityType.ToString(),
                                instrument.Currency,
                                instrument.Expiry,
                                instrument.ActiveFrom,
                                instrument.ActiveTo,
                                instrument.UpdatedAt))
                            .ToArray());
                })
            .WithName("GetInstruments")
            .WithSummary("Query the instrument-id mapping")
            .WithDescription(
                "Returns instrument ids with exchange, product, contract symbol, " +
                "expiry, and active range. Filter by exchange/product/symbol.")
            .Produces<IReadOnlyList<MarketInstrumentResponse>>(
                StatusCodes.Status200OK)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/bars",
                async Task<Ok<MarketBarListResponse>> (
                    int instrumentId,
                    string resolution,
                    DateTimeOffset start,
                    DateTimeOffset end,
                    IMarketDataQueryService service,
                    CancellationToken cancellationToken) =>
                {
                    var result = await service.GetBarsAsync(
                        instrumentId,
                        resolution,
                        start,
                        end,
                        cancellationToken);
                    return TypedResults.Ok(result);
                })
            .WithName("GetHistoricalBars")
            .WithSummary("Query historical market bars")
            .WithDescription(
                "Reads one-minute or derived bars for a half-open [start, end) range.")
            .Produces<MarketBarListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/archive/bars",
                async Task<Ok<MarketBarListResponse>> (
                    int instrumentId,
                    DateOnly tradingDay,
                    string resolution,
                    IMarketDataArchiveService service,
                    CancellationToken cancellationToken) =>
                {
                    return TypedResults.Ok(await service.GetBarsAsync(
                        instrumentId,
                        tradingDay,
                        resolution,
                        cancellationToken));
                })
            .WithName("GetArchivedBars")
            .WithSummary("Read bars from a Parquet archive")
            .WithDescription(
                "Locates a verified archive partition by trading day, instrument, and resolution.")
            .Produces<MarketBarListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ApiKeyPolicies.Read);

        return app;
    }
}
