using TradingStudio.MarketData.Core;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class SessionCalendarTests
{
    [Test]
    public void ResolvesRegularDayAndBreakPeriods()
    {
        var calendar = ChinaFuturesSessions.Create("SHFE", "RB");

        Assert.Multiple(() =>
        {
            Assert.That(
                calendar.TryResolve(MarketTime(2026, 12, 3, 9, 30), out var morning),
                Is.True);
            Assert.That(morning.Session.Id, Is.EqualTo("Morning-1"));
            Assert.That(morning.TradingDay, Is.EqualTo(new DateOnly(2026, 12, 3)));

            Assert.That(
                calendar.TryResolve(MarketTime(2026, 12, 3, 10, 20), out _),
                Is.False);
            Assert.That(
                calendar.TryResolve(MarketTime(2026, 12, 3, 13, 30), out var afternoon),
                Is.True);
            Assert.That(afternoon.Session.Id, Is.EqualTo("Afternoon"));
        });
    }

    [TestCase("RB", "Night")]
    [TestCase("AU", "Night")]
    public void AssignsEarlyNightSessionToNextTradingDay(
        string product,
        string expectedSession)
    {
        var calendar = ChinaFuturesSessions.Create("SHFE", product);

        Assert.That(
            calendar.TryResolve(MarketTime(2026, 12, 3, 21, 30), out var match),
            Is.True);
        Assert.That(match.Session.Id, Is.EqualTo(expectedSession));
        Assert.That(match.TradingDay, Is.EqualTo(new DateOnly(2026, 12, 4)));
    }

    [Test]
    public void ResolvesPostMidnightSessionAndRollsWeekend()
    {
        var calendar = ChinaFuturesSessions.Create("SHFE", "AU");

        Assert.That(
            calendar.TryResolve(MarketTime(2026, 12, 5, 1, 30), out var match),
            Is.True);
        Assert.That(match.Session.Id, Is.EqualTo("Night"));
        Assert.That(match.TradingDay, Is.EqualTo(new DateOnly(2026, 12, 7)));
    }

    [Test]
    public void ExcludesProductsWithoutNightSessions()
    {
        var calendar = ChinaFuturesSessions.Create("CZCE", "WH");

        Assert.That(
            calendar.TryResolve(MarketTime(2026, 12, 3, 21, 30), out _),
            Is.False);
    }

    [Test]
    public void IneLowSulfurFuelOilNightEndsAt2300()
    {
        var calendar = ChinaFuturesSessions.Create("INE", "LU");

        Assert.Multiple(() =>
        {
            Assert.That(
                calendar.TryResolve(
                    MarketTime(2026, 12, 3, 22, 30),
                    out var night),
                Is.True);
            Assert.That(night.TradingDay, Is.EqualTo(new DateOnly(2026, 12, 4)));
            Assert.That(
                calendar.TryResolve(
                    MarketTime(2026, 12, 3, 23, 30),
                    out _),
                Is.False);
            Assert.That(
                calendar.TryResolve(
                    MarketTime(2026, 12, 4, 1, 0),
                    out _),
                Is.False);
        });
    }

    [TestCase("PK")]
    [TestCase("UR")]
    [TestCase("SF")]
    [TestCase("SM")]
    public void ExcludesCzceProductsWithoutNightSession(string product)
    {
        var calendar = ChinaFuturesSessions.Create("CZCE", product);

        Assert.That(
            calendar.TryResolve(
                MarketTime(2026, 12, 3, 21, 30),
                out _),
            Is.False);
    }

    [TestCase("SHFE", "CU", 2026, 12, 4, 0, 30, "Night")]
    [TestCase("INE", "BC", 2026, 12, 4, 0, 30, "Night")]
    [TestCase("CFFEX", "IF", 2026, 12, 3, 10, 15, "Morning")]
    [TestCase("CFFEX", "IF", 2026, 12, 3, 13, 10, "Afternoon")]
    [TestCase("CFFEX", "T", 2026, 12, 3, 15, 10, "Afternoon")]
    public void ResolvesProductSpecificSessions(
        string exchange,
        string product,
        int year,
        int month,
        int day,
        int hour,
        int minute,
        string expectedSession)
    {
        var calendar = ChinaFuturesSessions.Create(exchange, product);

        Assert.That(
            calendar.TryResolve(
                MarketTime(year, month, day, hour, minute),
                out var match),
            Is.True);
        Assert.That(match.Session.Id, Is.EqualTo(expectedSession));
    }

    [Test]
    public void ExcludesIneContainerFreightNightSession()
    {
        var calendar = ChinaFuturesSessions.Create("INE", "EC");

        Assert.That(
            calendar.TryResolve(MarketTime(2026, 12, 3, 21, 30), out _),
            Is.False);
    }

    [Test]
    public void TradingDayRangeIncludesFridayNightForMonday()
    {
        var calendar = ChinaFuturesSessions.Create("SHFE", "RB");

        Assert.That(
            calendar.TryGetTradingDayRange(
                new DateOnly(2026, 12, 7),
                out var start,
                out var end),
            Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(start, Is.EqualTo(MarketTime(2026, 12, 4, 21, 0)));
            Assert.That(end, Is.EqualTo(MarketTime(2026, 12, 7, 15, 0)));
        });
    }

    private static DateTimeOffset MarketTime(
        int year,
        int month,
        int day,
        int hour,
        int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.FromHours(8));
}
