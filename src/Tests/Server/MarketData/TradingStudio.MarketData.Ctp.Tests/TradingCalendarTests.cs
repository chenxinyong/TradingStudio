using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class TradingCalendarTests
{
    [Test]
    public void HolidayMondayMovesFridayNightToTuesday()
    {
        var calendar = new TradingCalendar(
        [
            new DateOnly(2026, 12, 3),
            new DateOnly(2026, 12, 4),
            new DateOnly(2026, 12, 8)
        ]);
        var sessions = ChinaFuturesSessions.Create(
            "SHFE",
            "RB",
            calendar);

        Assert.Multiple(() =>
        {
            Assert.That(
                calendar.NextTradingDay(new DateOnly(2026, 12, 4)),
                Is.EqualTo(new DateOnly(2026, 12, 8)));
            Assert.That(
                sessions.TryResolve(
                    MarketTime(2026, 12, 4, 21, 30),
                    out var night),
                Is.True);
            Assert.That(
                night.TradingDay,
                Is.EqualTo(new DateOnly(2026, 12, 8)));
            Assert.That(
                sessions.TryGetTradingDayRange(
                    new DateOnly(2026, 12, 8),
                    out var start,
                    out var end),
                Is.True);
            Assert.That(start, Is.EqualTo(MarketTime(2026, 12, 4, 21, 0)));
            Assert.That(end, Is.EqualTo(MarketTime(2026, 12, 8, 15, 0)));
        });
    }

    [Test]
    public void PreHolidayNightSessionIsClosed()
    {
        var calendar = new TradingCalendar(
        [
            new DateOnly(2026, 2, 12),
            new DateOnly(2026, 2, 13),
            new DateOnly(2026, 2, 24)
        ],
        [new DateOnly(2026, 2, 13)]);
        var sessions = ChinaFuturesSessions.Create(
            "SHFE",
            "RB",
            calendar);

        Assert.Multiple(() =>
        {
            Assert.That(
                sessions.TryResolve(
                    MarketTime(2026, 2, 13, 21, 30),
                    out _),
                Is.False);
            Assert.That(
                sessions.TryResolve(
                    MarketTime(2026, 2, 12, 21, 30),
                    out var thursdayNight),
                Is.True);
            Assert.That(
                thursdayNight.TradingDay,
                Is.EqualTo(new DateOnly(2026, 2, 13)));
            Assert.That(
                sessions.TryGetTradingDayRange(
                    new DateOnly(2026, 2, 24),
                    out var start,
                    out _),
                Is.True);
            Assert.That(start, Is.EqualTo(MarketTime(2026, 2, 24, 9, 0)));
        });
    }

    [Test]
    public void LongHolidayDoesNotUseFixedLookback()
    {
        var calendar = new TradingCalendar(
        [
            new DateOnly(2026, 9, 24),
            new DateOnly(2026, 9, 30),
            new DateOnly(2026, 10, 8)
        ],
        [
            new DateOnly(2026, 9, 24),
            new DateOnly(2026, 9, 30)
        ]);
        var sessions = ChinaFuturesSessions.Create(
            "DCE",
            "M",
            calendar);

        Assert.That(
            sessions.TryGetTradingDayRange(
                new DateOnly(2026, 10, 8),
                out var start,
                out var end),
            Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(start, Is.EqualTo(MarketTime(2026, 10, 8, 9, 0)));
            Assert.That(end, Is.EqualTo(MarketTime(2026, 10, 8, 15, 0)));
        });
    }

    [Test]
    public void CalendarFailsLoudlyWhenDateIsOutsideCoverage()
    {
        var calendar = new TradingCalendar(
        [
            new DateOnly(2026, 12, 3),
            new DateOnly(2026, 12, 4)
        ]);

        Assert.Throws<InvalidOperationException>(() =>
            calendar.NextTradingDay(new DateOnly(2026, 12, 4)));
    }

    [Test]
    public void LoadsReviewed2026CalendarData()
    {
        var directory = Path.Combine(
            AppContext.BaseDirectory,
            "data",
            "calendars");
        var calendar = TradingCalendarLoader.Load(
            directory,
            NullLogger.Instance);

        Assert.That(calendar, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(
                calendar!.IsTradingDay(new DateOnly(2026, 2, 24)),
                Is.True);
            Assert.That(
                calendar.IsTradingDay(new DateOnly(2026, 2, 17)),
                Is.False);
            Assert.That(
                calendar.IsNightSessionClosed(new DateOnly(2026, 2, 13)),
                Is.True);
            Assert.That(
                calendar.NextTradingDay(new DateOnly(2026, 2, 13)),
                Is.EqualTo(new DateOnly(2026, 2, 24)));
            Assert.That(
                calendar.PreviousTradingDay(new DateOnly(2026, 1, 5)),
                Is.EqualTo(new DateOnly(2025, 12, 31)));
        });
    }

    [Test]
    public void LoadsReviewed2027CalendarData()
    {
        var directory = Path.Combine(
            AppContext.BaseDirectory,
            "data",
            "calendars");
        var calendar = TradingCalendarLoader.Load(
            directory,
            NullLogger.Instance);

        Assert.That(calendar, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(
                calendar!.IsTradingDay(new DateOnly(2027, 1, 4)),
                Is.True);
            Assert.That(
                calendar.IsTradingDay(new DateOnly(2027, 1, 1)),
                Is.False);
            Assert.That(
                calendar.IsTradingDay(new DateOnly(2027, 2, 5)),
                Is.False);
            Assert.That(
                calendar.IsTradingDay(new DateOnly(2027, 2, 15)),
                Is.True);
            Assert.That(
                calendar.IsNightSessionClosed(new DateOnly(2026, 12, 31)),
                Is.True);
            Assert.That(
                calendar.IsNightSessionClosed(new DateOnly(2027, 2, 4)),
                Is.True);
            Assert.That(
                calendar.NextTradingDay(new DateOnly(2026, 12, 31)),
                Is.EqualTo(new DateOnly(2027, 1, 4)));
            Assert.That(
                calendar.NextTradingDay(new DateOnly(2027, 4, 2)),
                Is.EqualTo(new DateOnly(2027, 4, 6)));
            Assert.That(
                calendar.NextTradingDay(new DateOnly(2027, 4, 30)),
                Is.EqualTo(new DateOnly(2027, 5, 6)));
            Assert.That(
                calendar.NextTradingDay(new DateOnly(2027, 6, 8)),
                Is.EqualTo(new DateOnly(2027, 6, 10)));
            Assert.That(
                calendar.NextTradingDay(new DateOnly(2027, 9, 14)),
                Is.EqualTo(new DateOnly(2027, 9, 16)));
            Assert.That(
                calendar.NextTradingDay(new DateOnly(2027, 9, 30)),
                Is.EqualTo(new DateOnly(2027, 10, 8)));
            Assert.That(
                calendar.TradingDays.Count(day => day.Year == 2027),
                Is.EqualTo(243));
            Assert.Throws<InvalidOperationException>(() =>
                calendar.NextTradingDay(new DateOnly(2027, 12, 31)));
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
