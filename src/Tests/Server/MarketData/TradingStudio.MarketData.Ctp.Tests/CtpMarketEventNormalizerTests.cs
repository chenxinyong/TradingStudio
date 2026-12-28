using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class CtpMarketEventNormalizerTests
{
    [Test]
    public void SplitsSnapshotIntoNeutralEvents()
    {
        var normalizer = CreateNormalizer();
        var events = new List<MarketDataEnvelope>();

        Assert.That(
            normalizer.TryNormalize(CreateSnapshot(), events, out var error),
            Is.True,
            error);
        Assert.Multiple(() =>
        {
            Assert.That(events, Has.Count.EqualTo(3));
            Assert.That(
                events.Select(marketEvent => marketEvent.Header.Kind),
                Is.EquivalentTo(new[]
                {
                    MarketEventKind.Trade,
                    MarketEventKind.Quote,
                    MarketEventKind.InstrumentState
                }));
            Assert.That(events[0].Trade!.Value.Price, Is.EqualTo(3080m));
            Assert.That(events[0].Trade!.Value.CumulativeVolume, Is.EqualTo(1200));
            Assert.That(events[1].Quote!.Value.BidPrice, Is.EqualTo(3079m));
            Assert.That(events[2].State!.Value.OpenInterest, Is.EqualTo(50000m));
        });
    }

    [Test]
    public void EmitsDepthEventsForFiveLevels()
    {
        var normalizer = CreateNormalizer();
        var events = new List<MarketDataEnvelope>();
        var snapshot = CreateSnapshot() with
        {
            BidPrice2 = 3078,
            BidVolume2 = 5,
            BidPrice5 = 3075,
            BidVolume5 = 9,
            AskPrice2 = 3082,
            AskVolume2 = 4,
            AskPrice5 = 3085,
            AskVolume5 = 8
        };

        Assert.That(
            normalizer.TryNormalize(snapshot, events, out var error),
            Is.True,
            error);
        var depths = events
            .Where(marketEvent => marketEvent.Header.Kind == MarketEventKind.Depth)
            .Select(marketEvent => marketEvent.Depth!.Value)
            .ToArray();
        Assert.That(depths, Has.Length.EqualTo(4));
        Assert.Multiple(() =>
        {
            Assert.That(
                depths.Any(depth =>
                    depth.Side == DepthSide.Bid &&
                    depth.Level == 2 &&
                    depth.Price == 3078m &&
                    depth.Size == 5),
                Is.True);
            Assert.That(
                depths.Any(depth =>
                    depth.Side == DepthSide.Bid &&
                    depth.Level == 5 &&
                    depth.Price == 3075m &&
                    depth.Size == 9),
                Is.True);
            Assert.That(
                depths.Any(depth =>
                    depth.Side == DepthSide.Ask &&
                    depth.Level == 2 &&
                    depth.Price == 3082m &&
                    depth.Size == 4),
                Is.True);
            Assert.That(
                depths.Any(depth =>
                    depth.Side == DepthSide.Ask &&
                    depth.Level == 5 &&
                    depth.Price == 3085m &&
                    depth.Size == 8),
                Is.True);
        });
    }

    [Test]
    public void KnownIssue_FiveLevelDepthSharesSequenceAndKind()
    {
        // Stage 1 复现用例（D-01）：同一快照的多个 Depth 事件共享 (Sequence, Kind)。
        var normalizer = CreateNormalizer();
        var events = new List<MarketDataEnvelope>();
        var snapshot = CreateSnapshot() with
        {
            BidPrice2 = 3078,
            BidVolume2 = 5,
            BidPrice3 = 3077,
            BidVolume3 = 6,
            AskPrice2 = 3082,
            AskVolume2 = 4
        };

        Assert.That(
            normalizer.TryNormalize(snapshot, events, out var error),
            Is.True,
            error);
        var depths = events
            .Where(marketEvent => marketEvent.Header.Kind == MarketEventKind.Depth)
            .ToArray();
        Assert.That(depths, Has.Length.EqualTo(3));
        Assert.That(
            depths.Select(item => item.Header.Sequence).Distinct().ToArray(),
            Has.Length.EqualTo(1));
        Assert.That(
            depths.Select(item => item.Header.Kind).Distinct(),
            Is.EqualTo(new[] { MarketEventKind.Depth }));
    }

    [Test]
    public void RejectsOutOfOrderTicks()
    {
        var normalizer = CreateNormalizer();
        var events = new List<MarketDataEnvelope>();
        var first = CreateSnapshot();
        normalizer.TryNormalize(first, events, out _);
        var earlier = first with
        {
            UpdateTime = "21:29:59",
            UpdateMilliseconds = 999
        };

        Assert.That(normalizer.TryNormalize(earlier, events, out var error), Is.False);
        Assert.That(error, Does.Contain("乱序"));
    }

    [Test]
    public void RejectsTradingDayMismatch()
    {
        var normalizer = CreateNormalizer();
        var snapshot = CreateSnapshot() with { TradingDay = "20261202" };

        Assert.That(
            normalizer.TryNormalize(snapshot, [], out var error),
            Is.False);
        Assert.That(error, Does.Contain("不一致"));
    }

    [Test]
    public void ResolvesSnapshotWhenCtpOmitsExchange()
    {
        var normalizer = CreateNormalizer();
        var events = new List<MarketDataEnvelope>();
        var snapshot = CreateSnapshot() with { ExchangeId = string.Empty };

        Assert.That(
            normalizer.TryNormalize(snapshot, events, out var error),
            Is.True,
            error);
    }

    [Test]
    public async Task PipelineBroadcastsEveryEventToTwoConsumers()
    {
        using var pipeline = new CtpEventPipeline(
            CreateNormalizer(),
            consumerCapacity: 20);
        using var first = pipeline.Subscribe();
        using var second = pipeline.Subscribe();

        Assert.That(
            pipeline.TryProcess(CreateSnapshot(), out var error),
            Is.True,
            error);
        var firstBatch = await ReadBatch(first.Reader, 3);
        var secondBatch = await ReadBatch(second.Reader, 3);

        Assert.That(firstBatch, Is.EqualTo(secondBatch));
        Assert.That(pipeline.EventsWritten, Is.EqualTo(6));
        Assert.That(pipeline.Dropped, Is.Zero);
    }

    [Test]
    public void ReportsConsumerDrops()
    {
        using var pipeline = new CtpEventPipeline(
            CreateNormalizer(),
            consumerCapacity: 1);
        using var subscriber = pipeline.Subscribe();
        var snapshot = CreateSnapshot();

        Assert.That(pipeline.TryProcess(snapshot, out _), Is.True);

        Assert.That(pipeline.EventsWritten, Is.EqualTo(1));
        Assert.That(pipeline.Dropped, Is.EqualTo(2));
    }

    [Test]
    public void SharedSequenceContinuesAcrossNormalizerLifetimes()
    {
        var catalog = CreateCatalog();
        var sequence = new MarketEventSequence(41);
        var first = new CtpMarketEventNormalizer(catalog, sequence);
        var second = new CtpMarketEventNormalizer(catalog, sequence);
        var events = new List<MarketDataEnvelope>();

        Assert.That(
            first.TryNormalize(CreateSnapshot(), events, out var error),
            Is.True,
            error);
        Assert.That(events[0].Header.Sequence, Is.EqualTo(42));

        Assert.That(
            second.TryNormalize(
                CreateSnapshot() with { UpdateTime = "21:30:01" },
                events,
                out error),
            Is.True,
            error);
        Assert.That(events[0].Header.Sequence, Is.EqualTo(43));
    }

    private static CtpMarketEventNormalizer CreateNormalizer() =>
        new(CreateCatalog());

    private static InstrumentCatalog CreateCatalog()
    {
        var catalog = new InstrumentCatalog();
        var mapper = new CtpSymbolMapper(catalog);
        mapper.Map(new CtpInstrument(
            "rb2701",
            "SHFE",
            true,
            "Futures",
            1m,
            10,
            new DateOnly(2027, 1, 15)));
        return catalog;
    }

    private static CtpTickSnapshot CreateSnapshot() =>
        new(
            "rb2701",
            "SHFE",
            "20261202",
            "20261203",
            DateTimeOffset.UtcNow,
            3080,
            1200,
            3_696_000,
            3079,
            20,
            3081,
            18,
            50_000,
            3050,
            3500,
            2600,
            "21:30:00",
            500);

    private static async Task<MarketDataEnvelope[]> ReadBatch(
        System.Threading.Channels.ChannelReader<MarketDataEnvelope> reader,
        int count)
    {
        var result = new MarketDataEnvelope[count];
        for (var index = 0; index < count; index++)
        {
            result[index] = await reader.ReadAsync();
        }

        return result;
    }
}
