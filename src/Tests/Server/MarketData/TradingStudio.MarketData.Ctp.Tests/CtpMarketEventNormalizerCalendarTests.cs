using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Core;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class CtpMarketEventNormalizerCalendarTests
{
    [Test]
    public void AcceptsFridayNightForTuesdayAfterHolidayMonday()
    {
        var normalizer = CreateNormalizer(
            new TradingCalendar(
            [
                new DateOnly(2026, 12, 3),
                new DateOnly(2026, 12, 4),
                new DateOnly(2026, 12, 8)
            ]));

        var accepted = normalizer.TryNormalize(
            Snapshot("20261204", "21:30:00", "20261208"),
            [],
            out var error);

        Assert.Multiple(() =>
        {
            Assert.That(accepted, Is.True, error);
            Assert.That(normalizer.Normalized, Is.EqualTo(1));
        });
    }

    [Test]
    public void RejectsNightOnPreHolidayTradingDay()
    {
        var normalizer = CreateNormalizer(
            new TradingCalendar(
            [
                new DateOnly(2026, 2, 12),
                new DateOnly(2026, 2, 13),
                new DateOnly(2026, 2, 24)
            ],
            [new DateOnly(2026, 2, 13)]));

        var accepted = normalizer.TryNormalize(
            Snapshot("20260213", "21:30:00", "20260224"),
            [],
            out var error,
            out var rejection);

        Assert.Multiple(() =>
        {
            Assert.That(accepted, Is.False);
            Assert.That(error, Does.Contain("交易时段"));
            Assert.That(
                rejection,
                Is.EqualTo(CtpNormalizationRejection.OutOfSession));
        });
    }

    [Test]
    public void RejectsHolidayDaySession()
    {
        var normalizer = CreateNormalizer(
            new TradingCalendar(
            [
                new DateOnly(2026, 2, 12),
                new DateOnly(2026, 2, 24)
            ]));

        var accepted = normalizer.TryNormalize(
            Snapshot("20260217", "09:30:00", "20260224"),
            [],
            out var error);

        Assert.Multiple(() =>
        {
            Assert.That(accepted, Is.False);
            Assert.That(error, Does.Contain("交易时段"));
        });
    }

    private static CtpMarketEventNormalizer CreateNormalizer(
        ITradingCalendar calendar)
    {
        var catalog = new InstrumentCatalog();
        new CtpSymbolMapper(catalog).Map(new CtpInstrument(
            "rb2701",
            "SHFE",
            true,
            "Futures",
            1m,
            10,
            new DateOnly(2027, 1, 15)));
        return new CtpMarketEventNormalizer(
            catalog,
            new MarketEventSequence(),
            calendar);
    }

    private static CtpTickSnapshot Snapshot(
        string actionDay,
        string updateTime,
        string tradingDay) =>
        new(
            "rb2701",
            "SHFE",
            actionDay,
            tradingDay,
            new DateTimeOffset(
                2026,
                1,
                1,
                0,
                0,
                0,
                TimeSpan.FromHours(8)),
            3500,
            100,
            350000,
            3499,
            10,
            3501,
            10,
            1000,
            3400,
            4000,
            3000,
            updateTime,
            0);
}
