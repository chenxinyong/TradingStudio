using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Consumer;
using TradingStudio.MarketData.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace TradingStudio.MarketData.Api.Tests;

public sealed class MarketDataApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IMarketDataConsumer>(
                new FakeMarketDataConsumer());
            services.AddSingleton<IMarketDataArchiveService>(
                new FakeArchiveService());
        });
    }

    private sealed class FakeMarketDataConsumer : IMarketDataConsumer
    {
        public ValueTask<MarketDataSchemaInfo> GetSchemaAsync(
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new MarketDataSchemaInfo(
                1,
                1,
                Enum.GetNames<MarketEventKind>(),
                Enum.GetNames<BarResolution>(),
                ["json", "websocket", "signalr", "parquet"]));

        public async IAsyncEnumerable<MarketDataEnvelope> StreamAsync(
            InstrumentId? instrument,
            MarketEventKind? kind,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield return new MarketDataEnvelope(
                new MarketEventHeader(
                    instrument ?? new InstrumentId(42),
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow,
                    1,
                    kind ?? MarketEventKind.Quote,
                    "test",
                    DataQuality.Complete),
                new QuoteEvent(99m, 2, 101m, 3));
        }

        public ValueTask<IReadOnlyList<MarketBar>> GetBarsAsync(
            InstrumentId instrument,
            BarResolution resolution,
            DateTimeOffset start,
            DateTimeOffset end,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<MarketBar>>([]);

        public ValueTask<IReadOnlyList<MarketInstrument>> GetInstrumentsAsync(
            string? exchange,
            string? product,
            string? symbol,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<MarketInstrument>>(
            [
                new MarketInstrument(
                    new InstrumentId(42),
                    "CN",
                    exchange ?? "SHFE",
                    product ?? "RB",
                    symbol ?? "rb2701",
                    SecurityType.Future,
                    "CNY",
                    new DateOnly(2027, 1, 15),
                    null,
                    null,
                    DateTimeOffset.UtcNow)
            ]);
    }

    private sealed class FakeArchiveService : IMarketDataArchiveService
    {
        public ValueTask<MarketBarListResponse> GetBarsAsync(
            int instrumentId,
            DateOnly tradingDay,
            string resolution,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new MarketBarListResponse(
                instrumentId,
                resolution,
                new DateTimeOffset(
                    tradingDay.ToDateTime(TimeOnly.MinValue),
                    TimeSpan.Zero),
                new DateTimeOffset(
                    tradingDay.AddDays(1).ToDateTime(TimeOnly.MinValue),
                    TimeSpan.Zero),
                []));
    }
}
