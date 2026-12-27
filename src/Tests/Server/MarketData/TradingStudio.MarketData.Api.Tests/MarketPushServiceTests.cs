using System.Runtime.CompilerServices;
using System.Threading.Channels;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Api.Push;
using TradingStudio.MarketData.Consumer;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace TradingStudio.MarketData.Api.Tests;

public sealed class MarketPushServiceTests
{
    [Test]
    public async Task LatestModeMergesSnapshotEvents()
    {
        var consumer = new ChannelConsumer();
        using var service = CreateService(consumer);
        await service.StartAsync(CancellationToken.None);

        await using var stream = service.Subscribe(
            new MarketSubscription(
                [42],
                MarketEventKind.Quote,
                MarketPushMode.Latest),
            CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await consumer.PublishAsync(CreateEnvelope(
            1,
            MarketEventKind.Trade,
            trade: new TradeEvent(
                100m,
                1,
                10,
                1_000m,
                TradeDirection.Unknown)));
        await consumer.PublishAsync(CreateEnvelope(
            1,
            MarketEventKind.Quote,
            quote: new QuoteEvent(99m, 2, 101m, 3)));
        await consumer.PublishAsync(CreateEnvelope(
            1,
            MarketEventKind.InstrumentState,
            state: new InstrumentStateEvent(
                5m,
                null,
                null,
                null,
                TradingStatus.Open)));

        MarketPushBatch? received = null;
        await foreach (var batch in stream.WithCancellation(timeout.Token))
        {
            if (!batch.IsSnapshot)
            {
                received = batch;
                break;
            }
        }

        Assert.That(received, Is.Not.Null);
        Assert.That(received!.Ticks, Has.Length.EqualTo(1));
        var tick = received.Ticks[0];
        Assert.Multiple(() =>
        {
            Assert.That(tick.InstrumentId, Is.EqualTo(42));
            Assert.That(tick.Sequence, Is.EqualTo(1));
            Assert.That(tick.ExchangeTimeUnixMs, Is.GreaterThan(0));
            Assert.That(tick.ReceiveTimeUnixMs, Is.GreaterThan(0));
            Assert.That(tick.LastPrice, Is.EqualTo(100m));
            Assert.That(tick.Volume, Is.EqualTo(10));
            Assert.That(tick.BidPrice1, Is.EqualTo(99m));
            Assert.That(tick.AskPrice1, Is.EqualTo(101m));
            Assert.That(tick.OpenInterest, Is.EqualTo(5m));
            Assert.That(tick.Bids, Is.Null);
            Assert.That(tick.Asks, Is.Null);
        });

        await service.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task DepthFiveSubscriptionCarriesFiveLevels()
    {
        var consumer = new ChannelConsumer();
        using var service = CreateService(consumer);
        await service.StartAsync(CancellationToken.None);

        await using var stream = service.Subscribe(
            new MarketSubscription(
                [42],
                null,
                MarketPushMode.Latest,
                Depth: 5),
            CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await consumer.PublishAsync(CreateEnvelope(
            1,
            MarketEventKind.Quote,
            quote: new QuoteEvent(99m, 2, 101m, 3)));
        await consumer.PublishAsync(CreateEnvelope(
            1,
            MarketEventKind.Depth,
            depth: new DepthEvent(
                DepthSide.Bid,
                2,
                98m,
                4,
                DepthOperation.Upsert)));
        await consumer.PublishAsync(CreateEnvelope(
            1,
            MarketEventKind.Depth,
            depth: new DepthEvent(
                DepthSide.Ask,
                5,
                105m,
                7,
                DepthOperation.Upsert)));

        MarketPushBatch? received = null;
        await foreach (var batch in stream.WithCancellation(timeout.Token))
        {
            if (!batch.IsSnapshot)
            {
                received = batch;
                break;
            }
        }

        Assert.That(received, Is.Not.Null);
        var tick = received!.Ticks.Single();
        Assert.Multiple(() =>
        {
            Assert.That(tick.Bids, Is.Not.Null);
            Assert.That(tick.Asks, Is.Not.Null);
            Assert.That(tick.Bids!, Has.Count.EqualTo(5));
            Assert.That(tick.Asks!, Has.Count.EqualTo(5));
            Assert.That(tick.Bids![0], Is.EqualTo(new MarketPushDepthLevel(99m, 2)));
            Assert.That(tick.Bids[1], Is.EqualTo(new MarketPushDepthLevel(98m, 4)));
            Assert.That(tick.Bids[4], Is.EqualTo(new MarketPushDepthLevel(0m, 0)));
            Assert.That(tick.Asks![4], Is.EqualTo(new MarketPushDepthLevel(105m, 7)));
        });
        var latest = service.GetLatest([42]);
        Assert.That(latest, Has.Count.EqualTo(1));
        Assert.That(latest[0].Bids, Has.Count.EqualTo(5));

        await service.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task RawModeKeepsEverySnapshot()
    {
        var consumer = new ChannelConsumer();
        using var service = CreateService(consumer);
        await service.StartAsync(CancellationToken.None);

        await using var stream = service.Subscribe(
            new MarketSubscription(
                [42],
                null,
                MarketPushMode.Raw),
            CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        for (var sequence = 1L; sequence <= 2; sequence++)
        {
            await consumer.PublishAsync(CreateEnvelope(
                sequence,
                MarketEventKind.Quote,
                quote: new QuoteEvent(
                    sequence == 1 ? 99m : 100m,
                    2,
                    sequence == 1 ? 101m : 102m,
                    3)));
        }

        var ticks = new List<MarketTickDto>();
        await foreach (var batch in stream.WithCancellation(timeout.Token))
        {
            if (batch.IsSnapshot)
            {
                continue;
            }

            ticks.AddRange(batch.Ticks);
            if (ticks.Count >= 2)
            {
                break;
            }
        }

        Assert.That(ticks, Has.Count.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(ticks[0].Sequence, Is.EqualTo(1));
            Assert.That(ticks[1].Sequence, Is.EqualTo(2));
            Assert.That(
                (ticks[0].Flags | ticks[1].Flags) & MarketTickFlags.Coalesced,
                Is.Zero);
        });

        await service.StopAsync(CancellationToken.None);
    }

    private static MarketPushService CreateService(ChannelConsumer consumer) =>
        new(
            consumer,
            Options.Create(new MarketPushOptions
            {
                FlushTickMilliseconds = 10,
                LatestBatchIntervalMilliseconds = 10,
                RawBatchIntervalMilliseconds = 10,
                SnapshotMergeWindowMilliseconds = 5,
                OutboundQueueBatches = 16
            }),
            NullLogger<MarketPushService>.Instance);

    private static MarketDataEnvelope CreateEnvelope(
        long sequence,
        MarketEventKind kind,
        TradeEvent? trade = null,
        QuoteEvent? quote = null,
        InstrumentStateEvent? state = null,
        DepthEvent? depth = null)
    {
        var header = new MarketEventHeader(
            new InstrumentId(42),
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            sequence,
            kind,
            "test",
            DataQuality.Complete);
        return kind switch
        {
            MarketEventKind.Trade => new MarketDataEnvelope(header, trade!.Value),
            MarketEventKind.Quote => new MarketDataEnvelope(header, quote!.Value),
            MarketEventKind.InstrumentState => new MarketDataEnvelope(header, state!.Value),
            MarketEventKind.Depth => new MarketDataEnvelope(header, depth!.Value),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    private sealed class ChannelConsumer : IMarketDataConsumer
    {
        private readonly Channel<MarketDataEnvelope> _events =
            Channel.CreateUnbounded<MarketDataEnvelope>();

        public ValueTask PublishAsync(MarketDataEnvelope marketEvent) =>
            _events.Writer.WriteAsync(marketEvent);

        public ValueTask<MarketDataSchemaInfo> GetSchemaAsync(
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new MarketDataSchemaInfo(
                1,
                1,
                Enum.GetNames<MarketEventKind>(),
                Enum.GetNames<BarResolution>(),
                ["json", "websocket", "parquet"]));

        public async IAsyncEnumerable<MarketDataEnvelope> StreamAsync(
            InstrumentId? instrument,
            MarketEventKind? kind,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var marketEvent in _events.Reader.ReadAllAsync(
                cancellationToken))
            {
                yield return marketEvent;
            }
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
            ValueTask.FromResult<IReadOnlyList<MarketInstrument>>([]);
    }
}
