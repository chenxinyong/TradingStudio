using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Api;
using TradingStudio.MarketData.Consumer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace TradingStudio.MarketData.Api.Tests;

public sealed class ApiKeyAuthTests
{
    private const string FullKey = "full-test-key";
    private const string ReadOnlyKey = "read-test-key";

    [Test]
    public async Task RejectsMissingApiKey()
    {
        using var factory = new ApiKeyApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/schema");

        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(
            response.Headers.WwwAuthenticate.ToString(),
            Does.Contain("ApiKey"));
    }

    [Test]
    public async Task ReadKeyCanReadButCannotStream()
    {
        using var factory = new ApiKeyApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-API-Key", ReadOnlyKey);

        var schema = await client.GetAsync("/api/schema");
        var negotiate = await client.PostAsync(
            "/hub/marketdata/negotiate?negotiateVersion=1",
            content: null);

        Assert.Multiple(() =>
        {
            Assert.That(schema.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(
                negotiate.StatusCode,
                Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task SignalRRequiresKeyAndStreamsWithFullKey()
    {
        using var factory = new ApiKeyApiFactory();
        using var client = factory.CreateClient();

        var negotiateWithoutKey = await client.PostAsync(
            "/hub/marketdata/negotiate?negotiateVersion=1",
            content: null);
        Assert.That(
            negotiateWithoutKey.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        await using var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(factory.Server.BaseAddress, "hub/marketdata"),
                options =>
                {
                    options.HttpMessageHandlerFactory =
                        _ => factory.Server.CreateHandler();
                    options.Headers.Add("X-API-Key", FullKey);
                    // WebApplicationFactory 的 TestServer 不监听真实端口，
                    // WebSocket 传输需要真实网络；测试使用 LongPolling 验证同一 Hub。
                    options.Transports = HttpTransportType.LongPolling;
                })
            .AddJsonProtocol(options =>
                options.PayloadSerializerOptions.Converters.Add(
                    new JsonStringEnumConverter()))
            .Build();
        await connection.StartAsync();

        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromSeconds(10));
        var ticks = new List<MarketTickDto>();
        var subscription = new MarketSubscription(
            [42],
            MarketEventKind.Quote,
            MarketPushMode.Latest);
        await foreach (var batch in connection.StreamAsync<MarketPushBatch>(
            "Stream",
            subscription,
            cancellation.Token))
        {
            ticks.AddRange(batch.Ticks);
            break;
        }

        Assert.That(ticks, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(ticks[0].InstrumentId, Is.EqualTo(42));
            Assert.That(ticks[0].BidPrice1, Is.EqualTo(99m));
            Assert.That(ticks[0].AskPrice1, Is.EqualTo(101m));
        });
    }

    private static string Hash(string value) =>
        "sha256:" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(value)))
            .ToLowerInvariant();

    private sealed class ApiKeyApiFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ApiKey:Enabled"] = "true",
                        ["ApiKey:HeaderName"] = "X-API-Key",
                        ["ApiKey:Keys:0:Name"] = "full",
                        ["ApiKey:Keys:0:Hash"] = Hash(FullKey),
                        ["ApiKey:Keys:0:Scopes:0"] = "marketdata.read",
                        ["ApiKey:Keys:0:Scopes:1"] = "marketdata.stream",
                        ["ApiKey:Keys:1:Name"] = "read",
                        ["ApiKey:Keys:1:Hash"] = Hash(ReadOnlyKey),
                        ["ApiKey:Keys:1:Scopes:0"] = "marketdata.read",
                        ["MarketPush:Transports"] = "LongPolling"
                    });
            });
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IMarketDataConsumer>(
                    new FakeMarketDataConsumer());
                services.AddSingleton<IMarketDataArchiveService>(
                    new FakeArchiveService());
            });
        }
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

        public ValueTask<IReadOnlyList<MarketInstrument>> GetInstrumentsAsync(
            string? exchange,
            string? product,
            string? symbol,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<MarketInstrument>>([]);

        public ValueTask<IReadOnlyList<MarketBar>> GetBarsAsync(
            InstrumentId instrument,
            BarResolution resolution,
            DateTimeOffset start,
            DateTimeOffset end,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<MarketBar>>([]);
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
