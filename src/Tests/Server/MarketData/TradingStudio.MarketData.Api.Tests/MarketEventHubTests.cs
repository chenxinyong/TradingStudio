using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;
using NUnit.Framework;

namespace TradingStudio.MarketData.Api.Tests;

public sealed class MarketEventHubTests
{
    [Test]
    public async Task FiltersByInstrumentAndKind()
    {
        using var hub = new MarketEventHub();
        using var subscription = hub.Subscribe(
            new InstrumentId(42),
            MarketEventKind.Quote);
        var matching = Quote(new InstrumentId(42), 1);
        hub.Publish(Quote(new InstrumentId(43), 2));
        hub.Publish(Trade(new InstrumentId(42), 3));
        hub.Publish(matching);

        await using var reader = subscription.ReadAllAsync(
            CancellationToken.None).GetAsyncEnumerator();
        Assert.That(await reader.MoveNextAsync(), Is.True);
        Assert.That(reader.Current, Is.EqualTo(matching));
    }

    [Test]
    public void ReportsDropsWhenSubscriberQueueIsFull()
    {
        using var hub = new MarketEventHub(capacity: 1);
        using var subscription = hub.Subscribe();

        Assert.That(
            hub.Publish(Quote(new InstrumentId(42), 1)),
            Is.True);
        Assert.That(
            hub.Publish(Quote(new InstrumentId(42), 2)),
            Is.False);

        var metrics = hub.GetMetrics();
        Assert.Multiple(() =>
        {
            Assert.That(metrics.Published, Is.EqualTo(2));
            Assert.That(metrics.Dropped, Is.EqualTo(1));
        });
    }

    private static MarketDataEnvelope Quote(InstrumentId instrument, long sequence) =>
        new(
            Header(instrument, sequence, MarketEventKind.Quote),
            new QuoteEvent(99m, 2, 101m, 3));

    private static MarketDataEnvelope Trade(InstrumentId instrument, long sequence) =>
        new(
            Header(instrument, sequence, MarketEventKind.Trade),
            new TradeEvent(100m, 1, 1, 100m, TradeDirection.Unknown));

    private static MarketEventHeader Header(
        InstrumentId instrument,
        long sequence,
        MarketEventKind kind) =>
        new(
            instrument,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            sequence,
            kind,
            "test",
            DataQuality.Complete);
}
