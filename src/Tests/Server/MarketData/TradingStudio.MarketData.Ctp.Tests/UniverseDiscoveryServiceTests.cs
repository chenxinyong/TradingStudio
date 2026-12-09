using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class UniverseDiscoveryServiceTests
{
    [Test]
    public void FiltersInactiveExpiredAndOptionContracts()
    {
        var options = new WorkerOptions
        {
            DatabasePath = "market.duckdb",
            HealthPath = "health.json",
            ExpiryGraceDays = 1
        };
        var service = new UniverseDiscoveryService(
            options,
            NullLogger.Instance);
        var today = new DateOnly(2026, 12, 5);
        var contracts = new[]
        {
            Contract("rb2701", "SHFE", today.AddMonths(1), isTrading: true),
            Contract("rb2612", "SHFE", today.AddDays(-2), isTrading: true),
            Contract("au2702", "SHFE", today.AddMonths(1), isTrading: false),
            Contract("m2701", "DCE", null, isTrading: true),
            Contract("cu2701", "SHFE", today.AddMonths(1), isTrading: true,
                productClass: "Options"),
            Contract("rb2701", "SHFE", today.AddMonths(1), isTrading: true)
        };

        var filtered = service.Filter(contracts, today);

        Assert.That(filtered, Has.Count.EqualTo(1));
        Assert.That(filtered[0].InstrumentId, Is.EqualTo("rb2701"));
    }

    [Test]
    public void RejectsUniverseLargerThanConfiguredMaximum()
    {
        var options = new WorkerOptions
        {
            DatabasePath = "market.duckdb",
            HealthPath = "health.json",
            MaxInstruments = 1
        };
        var service = new UniverseDiscoveryService(
            options,
            NullLogger.Instance);
        var today = new DateOnly(2026, 12, 5);

        Assert.Throws<InvalidOperationException>(() =>
            service.Filter(
                [
                    Contract("rb2701", "SHFE", today.AddMonths(1), true),
                    Contract("m2701", "DCE", today.AddMonths(1), true)
                ],
                today));
    }

    private static CtpInstrument Contract(
        string instrument,
        string exchange,
        DateOnly? expiry,
        bool isTrading,
        string productClass = "Futures") =>
        new(
            instrument,
            exchange,
            isTrading,
            productClass,
            1m,
            10,
            expiry);
}
