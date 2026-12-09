using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Aggregation;
using TradingStudio.MarketData.Core;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class MinuteBarAggregatorTests
{
    private readonly InstrumentCatalog _catalog = CreateCatalog();

    [Test]
    public void ProducesDeterministicMinuteOhlcAndDeltas()
    {
        var first = CreateAggregator();
        var second = CreateAggregator();
        var events = new[]
        {
            Trade(1, "2026-12-03T09:00:00+08:00", 100, 1_000, 100_000),
            Trade(2, "2026-12-03T09:00:30+08:00", 105, 1_005, 100_525),
            Trade(3, "2026-12-03T09:01:00+08:00", 103, 1_012, 101_260)
        };

        var firstBar = ProcessForCompletedBar(first, events);
        var secondBar = ProcessForCompletedBar(second, events);

        Assert.That(secondBar, Is.EqualTo(firstBar));
        Assert.Multiple(() =>
        {
            Assert.That(firstBar.Open, Is.EqualTo(100m));
            Assert.That(firstBar.High, Is.EqualTo(105m));
            Assert.That(firstBar.Low, Is.EqualTo(100m));
            Assert.That(firstBar.Close, Is.EqualTo(105m));
            Assert.That(firstBar.Volume, Is.EqualTo(5m));
            Assert.That(firstBar.QuoteVolume, Is.EqualTo(525m));
            Assert.That(firstBar.TradeCount, Is.EqualTo(2));
            Assert.That(firstBar.IsComplete, Is.True);
            Assert.That(firstBar.Revision, Is.Zero);
        });
    }

    [Test]
    public void FirstTickDoesNotPolluteVolume()
    {
        var aggregator = CreateAggregator();
        aggregator.TryProcess(
            Trade(1, "2026-12-03T09:00:00+08:00", 100, 50_000, 5_000_000),
            out _);
        var bars = aggregator.Flush();

        Assert.That(bars, Has.Count.EqualTo(1));
        Assert.That(bars[0].Volume, Is.Zero);
        Assert.That(bars[0].QuoteVolume, Is.Zero);
    }

    [Test]
    public void MarksCumulativeResetAsGapWithoutNegativeDelta()
    {
        var aggregator = CreateAggregator();
        aggregator.TryProcess(
            Trade(1, "2026-12-03T09:00:00+08:00", 100, 1_000, 100_000),
            out _);
        aggregator.TryProcess(
            Trade(2, "2026-12-03T09:00:30+08:00", 101, 100, 10_100),
            out _);
        var bar = aggregator.Flush().Single();

        Assert.Multiple(() =>
        {
            Assert.That(bar.Volume, Is.Zero);
            Assert.That(bar.QuoteVolume, Is.Zero);
            Assert.That(bar.HasGap, Is.True);
            Assert.That(bar.Quality, Is.EqualTo(DataQuality.Corrected));
        });
    }

    [Test]
    public void RevisesCompletedMinuteWhenLateTickArrives()
    {
        var aggregator = CreateAggregator();
        aggregator.TryProcess(
            Trade(1, "2026-12-03T09:00:30+08:00", 105, 1_000, 105_000),
            out _);
        aggregator.TryProcess(
            Trade(2, "2026-12-03T09:01:00+08:00", 103, 1_010, 106_030),
            out var completion);
        Assert.That(completion.BarCompleted, Is.True);

        var found = aggregator.TryProcess(
            Trade(3, "2026-12-03T09:00:10+08:00", 101, 995, 100_495),
            out var revision);

        Assert.That(found, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(revision.RevisedBar!.Value.Open, Is.EqualTo(101m));
            Assert.That(revision.RevisedBar!.Value.Close, Is.EqualTo(105m));
            Assert.That(revision.RevisedBar!.Value.Revision, Is.EqualTo(1));
            Assert.That(revision.RevisedBar!.Value.HasGap, Is.True);
        });
    }

    [Test]
    public void ResolvesNightSessionAcrossMidnight()
    {
        var aggregator = CreateAggregator();
        aggregator.TryProcess(
            Trade(1, "2026-12-03T21:00:00+08:00", 100, 1_000, 100_000),
            out _);
        aggregator.TryProcess(
            Trade(2, "2026-12-03T21:01:00+08:00", 101, 1_005, 100_505),
            out var transition);

        Assert.That(transition.BarCompleted, Is.True);
        Assert.That(
            transition.CompletedBar!.Value.TradingDay,
            Is.EqualTo(new DateOnly(2026, 12, 4)));
        Assert.That(
            transition.CompletedBar!.Value.SessionId,
            Is.EqualTo("Night"));
    }

    [Test]
    public void AttachesInstrumentStateToActiveMinute()
    {
        var aggregator = CreateAggregator();
        aggregator.TryProcess(
            Trade(1, "2026-12-03T09:00:00+08:00", 100, 1_000, 100_000),
            out _);
        var timestamp = DateTimeOffset.Parse(
            "2026-12-03T09:00:20+08:00",
            System.Globalization.CultureInfo.InvariantCulture);
        aggregator.TryProcess(
            new MarketDataEnvelope(
                new MarketEventHeader(
                    InstrumentIdFactory.Create(new InstrumentKey(
                        "CN",
                        "SHFE",
                        "RB",
                        "RB2701",
                        SecurityType.Future,
                        "CNY",
                        new DateOnly(2027, 1, 15))),
                    timestamp,
                    timestamp.ToUniversalTime(),
                    2,
                    MarketEventKind.InstrumentState,
                    "test",
                    DataQuality.Complete),
                new InstrumentStateEvent(
                    50_000m,
                    99m,
                    110m,
                    90m,
                    TradingStatus.Open)),
            out _);

        var bar = aggregator.Flush().Single();
        Assert.That(bar.OpenInterest, Is.EqualTo(50_000m));
        Assert.That(bar.SettlementPrice, Is.EqualTo(99m));
    }

    private static MarketBar ProcessForCompletedBar(
        MinuteBarAggregator aggregator,
        IEnumerable<MarketDataEnvelope> events)
    {
        foreach (var marketEvent in events)
        {
            if (aggregator.TryProcess(marketEvent, out var transition) &&
                transition.BarCompleted)
            {
                return transition.CompletedBar!.Value;
            }
        }

        throw new AssertionException("No bar completed.");
    }

    private MinuteBarAggregator CreateAggregator() => new(_catalog);

    private static InstrumentCatalog CreateCatalog()
    {
        var catalog = new InstrumentCatalog();
        var key = new InstrumentKey(
            "CN",
            "SHFE",
            "RB",
            "RB2701",
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, 1, 15));
        var definition = new InstrumentDefinition(
            InstrumentIdFactory.Create(key),
            key,
            1m,
            10m,
            1,
            null,
            null,
            ChinaFuturesSessions.CreateSessions("SHFE", "RB"));
        catalog.AddOrUpdate(definition);
        return catalog;
    }

    private static MarketDataEnvelope Trade(
        long sequence,
        string exchangeTime,
        decimal price,
        long cumulativeVolume,
        decimal cumulativeTurnover)
    {
        var timestamp = DateTimeOffset.Parse(
            exchangeTime,
            System.Globalization.CultureInfo.InvariantCulture);
        var instrument = new InstrumentKey(
            "CN",
            "SHFE",
            "RB",
            "RB2701",
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, 1, 15));
        return new MarketDataEnvelope(
            new MarketEventHeader(
                InstrumentIdFactory.Create(instrument),
                timestamp,
                timestamp.ToUniversalTime(),
                sequence,
                MarketEventKind.Trade,
                "test",
                DataQuality.Complete),
            new TradeEvent(
                price,
                0,
                cumulativeVolume,
                cumulativeTurnover,
                TradeDirection.Unknown));
    }
}
