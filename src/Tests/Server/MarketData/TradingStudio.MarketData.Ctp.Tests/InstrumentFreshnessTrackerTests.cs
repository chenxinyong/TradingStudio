using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Worker;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class InstrumentFreshnessTrackerTests
{
    [Test]
    public void SummarizesReceivingStaleAndMissingInstruments()
    {
        var catalog = new InstrumentCatalog();
        var contracts = new[]
        {
            new CtpInstrument(
                "rb2701",
                "SHFE",
                true,
                "Futures",
                1m,
                10,
                new DateOnly(2027, 1, 15)),
            new CtpInstrument(
                "m2701",
                "DCE",
                true,
                "Futures",
                1m,
                10,
                new DateOnly(2027, 1, 15))
        };
        var plan = new WorkerSubscriptionPlanner(catalog)
            .BuildUniverse(contracts, 1);
        var tracker = new InstrumentFreshnessTracker();
        tracker.UpdatePlan(plan);
        var now = DateTimeOffset.UtcNow;

        var before = tracker.Summarize(now, TimeSpan.FromSeconds(60));
        tracker.Mark(
            plan[0].Definition.Id,
            now.AddMilliseconds(-100),
            now);
        var after = tracker.Summarize(now, TimeSpan.FromSeconds(60));

        Assert.Multiple(() =>
        {
            Assert.That(before.Total, Is.EqualTo(2));
            Assert.That(before.Missing, Is.EqualTo(2));
            Assert.That(after.Receiving, Is.EqualTo(1));
            Assert.That(after.Missing, Is.EqualTo(1));
            Assert.That(after.Stale, Is.Zero);
            Assert.That(after.MaxEventLagSeconds, Is.GreaterThanOrEqualTo(0));
        });
    }
}
