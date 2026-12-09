using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Aggregation;
using TradingStudio.MarketData.Core;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class DerivedBarAggregatorTests
{
    [Test]
    public void DerivesAllRequestedIntradayAndDailyResolutions()
    {
        var aggregator = new DerivedBarAggregator();
        var minutes = Minutes(
            new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(8)),
            60,
            "Morning-1");

        var derived = aggregator.Aggregate(minutes);

        Assert.Multiple(() =>
        {
            Assert.That(
                derived.Count(bar => bar.Resolution == BarResolution.ThreeMinutes),
                Is.EqualTo(20));
            Assert.That(
                derived.Count(bar => bar.Resolution == BarResolution.FiveMinutes),
                Is.EqualTo(12));
            Assert.That(
                derived.Count(bar => bar.Resolution == BarResolution.FifteenMinutes),
                Is.EqualTo(4));
            Assert.That(
                derived.Count(bar => bar.Resolution == BarResolution.ThirtyMinutes),
                Is.EqualTo(2));
            Assert.That(
                derived.Count(bar => bar.Resolution == BarResolution.Hour),
                Is.EqualTo(1));
            Assert.That(
                derived.Count(bar => bar.Resolution == BarResolution.Day),
                Is.EqualTo(1));
            Assert.That(
                derived.Where(bar => bar.Resolution != BarResolution.Day)
                    .All(bar => bar.IsComplete),
                Is.True);
        });
    }

    [Test]
    public void DoesNotBridgeSessionBreak()
    {
        var aggregator = new DerivedBarAggregator();
        var beforeBreak = Minutes(
            new DateTimeOffset(2026, 12, 3, 10, 10, 0, TimeSpan.FromHours(8)),
            5,
            "Morning-1");
        var afterBreak = Minutes(
            new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.FromHours(8)),
            5,
            "Morning-2");

        var fiveMinute = aggregator
            .Aggregate([.. beforeBreak, .. afterBreak])
            .Where(bar => bar.Resolution == BarResolution.FiveMinutes)
            .ToArray();

        Assert.That(fiveMinute, Has.Length.EqualTo(2));
        Assert.That(fiveMinute[0].SessionId, Is.EqualTo("Morning-1"));
        Assert.That(fiveMinute[1].SessionId, Is.EqualTo("Morning-2"));
    }

    [Test]
    public void MarksSessionTailAsPartial()
    {
        var bars = new DerivedBarAggregator().Aggregate(Minutes(
            new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(8)),
            7,
            "Morning-1"));
        var fiveMinute = bars
            .Where(bar => bar.Resolution == BarResolution.FiveMinutes)
            .ToArray();

        Assert.That(fiveMinute, Has.Length.EqualTo(2));
        Assert.That(fiveMinute[0].IsComplete, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(fiveMinute[1].IsComplete, Is.False);
            Assert.That(fiveMinute[1].Quality, Is.EqualTo(DataQuality.Partial));
        });
    }

    [Test]
    public void DailyBarCombinesNightAndDayTradingSessions()
    {
        var night = Minutes(
            new DateTimeOffset(2026, 12, 3, 21, 0, 0, TimeSpan.FromHours(8)),
            2,
            "Night",
            new DateOnly(2026, 12, 4));
        var day = Minutes(
            new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.FromHours(8)),
            2,
            "Morning-1",
            new DateOnly(2026, 12, 4));

        var daily = new DerivedBarAggregator()
            .Aggregate([.. night, .. day])
            .Single(bar => bar.Resolution == BarResolution.Day);

        Assert.Multiple(() =>
        {
            Assert.That(daily.TradingDay, Is.EqualTo(new DateOnly(2026, 12, 4)));
            Assert.That(daily.Open, Is.EqualTo(100m));
            Assert.That(daily.Close, Is.EqualTo(101m));
            Assert.That(daily.Volume, Is.EqualTo(4m));
            Assert.That(daily.Start, Is.EqualTo(night[0].Start));
            Assert.That(daily.End, Is.EqualTo(day[^1].End));
        });
    }

    [Test]
    public void AlignsBucketsToSessionStartWhenRangeStartsMidSession()
    {
        var aggregator = new DerivedBarAggregator(Catalog());
        var minutes = Minutes(
            new DateTimeOffset(2026, 12, 3, 9, 3, 0, TimeSpan.FromHours(8)),
            2,
            "Morning-1");

        var fiveMinute = aggregator
            .Aggregate(minutes)
            .Single(bar => bar.Resolution == BarResolution.FiveMinutes);

        Assert.Multiple(() =>
        {
            Assert.That(
                fiveMinute.Start,
                Is.EqualTo(new DateTimeOffset(
                    2026,
                    12,
                    3,
                    9,
                    0,
                    0,
                    TimeSpan.FromHours(8))));
            Assert.That(
                fiveMinute.End,
                Is.EqualTo(new DateTimeOffset(
                    2026,
                    12,
                    3,
                    9,
                    5,
                    0,
                    TimeSpan.FromHours(8))));
            Assert.That(fiveMinute.IsComplete, Is.False);
            Assert.That(fiveMinute.Quality, Is.EqualTo(DataQuality.Partial));
        });
    }

    [Test]
    public void MarksDayCompleteOnlyWhenEverySessionIsCovered()
    {
        var aggregator = new DerivedBarAggregator(Catalog());
        var night = Minutes(
            new DateTimeOffset(2026, 12, 2, 21, 0, 0, TimeSpan.FromHours(8)),
            120,
            "Night",
            new DateOnly(2026, 12, 3));
        var morning1 = Minutes(
            new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(8)),
            75,
            "Morning-1",
            new DateOnly(2026, 12, 3));
        var morning2 = Minutes(
            new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.FromHours(8)),
            60,
            "Morning-2",
            new DateOnly(2026, 12, 3));
        var afternoon = Minutes(
            new DateTimeOffset(2026, 12, 3, 13, 30, 0, TimeSpan.FromHours(8)),
            90,
            "Afternoon",
            new DateOnly(2026, 12, 3));

        var fullDay = aggregator
            .Aggregate([.. night, .. morning1, .. morning2, .. afternoon])
            .Single(bar => bar.Resolution == BarResolution.Day);
        var partialDay = aggregator
            .Aggregate([.. night, .. morning1])
            .Single(bar => bar.Resolution == BarResolution.Day);

        Assert.Multiple(() =>
        {
            Assert.That(fullDay.IsComplete, Is.True);
            Assert.That(
                fullDay.Start,
                Is.EqualTo(new DateTimeOffset(
                    2026,
                    12,
                    2,
                    21,
                    0,
                    0,
                    TimeSpan.FromHours(8))));
            Assert.That(
                fullDay.End,
                Is.EqualTo(new DateTimeOffset(
                    2026,
                    12,
                    3,
                    15,
                    0,
                    0,
                    TimeSpan.FromHours(8))));
            Assert.That(partialDay.IsComplete, Is.False);
            Assert.That(partialDay.HasGap, Is.True);
        });
    }

    [Test]
    public void CarriesRevisionAndCorrectedQuality()
    {
        var minutes = Minutes(
            new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(8)),
            5,
            "Morning-1");
        minutes[2] = minutes[2] with
        {
            Revision = 3,
            HasGap = true,
            Quality = DataQuality.Corrected
        };

        var fiveMinute = new DerivedBarAggregator()
            .Aggregate(minutes)
            .Single(bar => bar.Resolution == BarResolution.FiveMinutes);

        Assert.Multiple(() =>
        {
            Assert.That(fiveMinute.Revision, Is.EqualTo(3));
            Assert.That(fiveMinute.HasGap, Is.True);
            Assert.That(fiveMinute.Quality, Is.EqualTo(DataQuality.Corrected));
        });
    }

    private static InstrumentCatalog Catalog()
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
        catalog.AddOrUpdate(new InstrumentDefinition(
            new InstrumentId(1),
            key,
            1m,
            10m,
            1,
            null,
            null,
            ChinaFuturesSessions.CreateSessions("SHFE", "RB")));
        return catalog;
    }

    private static MarketBar[] Minutes(
        DateTimeOffset start,
        int count,
        string sessionId,
        DateOnly? tradingDay = null) =>
        Enumerable.Range(0, count)
            .Select(index => new MarketBar(
                new InstrumentId(1),
                BarResolution.Minute,
                tradingDay ?? new DateOnly(2026, 12, 3),
                sessionId,
                start.AddMinutes(index),
                start.AddMinutes(index + 1),
                100 + index,
                100 + index,
                100 + index,
                100 + index,
                1,
                100 + index,
                1,
                1_000 + index,
                99,
                true,
                true,
                false,
                0,
                DataQuality.Complete,
                1))
            .ToArray();
}
