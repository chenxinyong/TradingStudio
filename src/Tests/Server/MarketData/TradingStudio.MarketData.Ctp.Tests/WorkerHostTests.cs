using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Consumer;
using TradingStudio.MarketData.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class WorkerHostTests
{
    [Test]
    public async Task WorkerHostSharesEventHubWithApiConsumer()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.WorkerHost.Tests",
            Guid.NewGuid().ToString("N"));
        using var factory = new WorkerHostFactory(directory);
        var hub = factory.Services.GetRequiredService<MarketEventHub>();
        var consumer = factory.Services
            .GetRequiredService<IMarketDataConsumer>();
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromSeconds(10));
        await using var enumerator = consumer
            .StreamAsync(null, null, cancellation.Token)
            .GetAsyncEnumerator(cancellation.Token);
        var moveNext = enumerator.MoveNextAsync().AsTask();
        while (!moveNext.IsCompleted)
        {
            hub.Publish(CreateQuote());
            await Task.Delay(20, cancellation.Token);
        }

        Assert.That(await moveNext, Is.True);
    }

    [Test]
    public async Task LiveEndpointIsIndependentOfReadiness()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.WorkerHost.Tests",
            Guid.NewGuid().ToString("N"));
        using var factory = new WorkerHostFactory(directory);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/live");

        Assert.That(
            response.StatusCode,
            Is.EqualTo(System.Net.HttpStatusCode.OK));
    }

    private static MarketDataEnvelope CreateQuote() =>
        new(
            new MarketEventHeader(
                new InstrumentId(42),
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                1,
                MarketEventKind.Quote,
                "test",
                DataQuality.Complete),
            new QuoteEvent(99m, 2, 101m, 3));

    private sealed class WorkerHostFactory(
        string directory) : WebApplicationFactory<Worker.WorkerHostMarker>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["MarketData:DatabasePath"] =
                            Path.Combine(directory, "market.duckdb"),
                        ["MarketData:HealthPath"] =
                            Path.Combine(directory, "health.json"),
                        ["MarketData:ArchivePath"] =
                            Path.Combine(directory, "archive"),
                        ["MarketData:Instruments:0"] = "rb2612"
                    });
            });
            builder.ConfigureServices(services =>
            {
                var descriptor = services.SingleOrDefault(descriptor =>
                    descriptor.ServiceType == typeof(IHostedService) &&
                    descriptor.ImplementationType ==
                        typeof(Worker.MarketDataWorker));
                if (descriptor is not null)
                {
                    services.Remove(descriptor);
                }
            });
        }
    }
}
