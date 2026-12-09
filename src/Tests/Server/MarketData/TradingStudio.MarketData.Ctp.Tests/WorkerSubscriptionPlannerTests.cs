using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Worker;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class WorkerSubscriptionPlannerTests
{
    [Test]
    public void BuildsStableNeutralSubscriptionPlan()
    {
        var catalog = new InstrumentCatalog();
        var planner = new WorkerSubscriptionPlanner(catalog);
        var plan = planner.Build(
            ["rb2612", "au2702"],
            [
                Contract("rb2612", "SHFE"),
                Contract("au2702", "SHFE")
            ],
            2);

        Assert.Multiple(() =>
        {
            Assert.That(plan, Has.Count.EqualTo(2));
            Assert.That(
                plan.Select(item => item.Definition.Id).Distinct().Count(),
                Is.EqualTo(2));
            Assert.That(plan.All(item => item.ShardIndex is >= 0 and < 2), Is.True);
            Assert.That(catalog.Count, Is.EqualTo(2));
        });
    }

    [Test]
    public void RejectsMissingAndNonTradingContracts()
    {
        var planner = new WorkerSubscriptionPlanner(new InstrumentCatalog());

        Assert.Throws<InvalidOperationException>(() =>
            planner.Build(["rb2612"], [], 1));
        Assert.Throws<InvalidOperationException>(() =>
            planner.Build(
                ["rb2612"],
                [Contract("rb2612", "SHFE") with { IsTrading = false }],
                1));
    }

    [Test]
    public void BuildsUniversePlanFromAllActiveFutures()
    {
        var catalog = new InstrumentCatalog();
        var planner = new WorkerSubscriptionPlanner(catalog);

        var plan = planner.BuildUniverse(
            [
                Contract("rb2701", "SHFE"),
                Contract("m2701", "DCE"),
                Contract("au2702", "SHFE") with { IsTrading = false }
            ],
            4);

        Assert.Multiple(() =>
        {
            Assert.That(plan, Has.Count.EqualTo(2));
            Assert.That(plan.All(item => item.ShardIndex is >= 0 and < 4), Is.True);
            Assert.That(
                plan.Select(item => item.Definition.Id).Distinct().Count(),
                Is.EqualTo(2));
            Assert.That(catalog.Count, Is.EqualTo(2));
        });
    }

    [Test]
    public void ResolvesCzceThreeAndFourDigitCodes()
    {
        var planner = new WorkerSubscriptionPlanner(new InstrumentCatalog());
        var contract = Contract("SA705", "CZCE") with
        {
            Expiry = new DateOnly(2027, 5, 15)
        };

        var plan = planner.Build(["SA2705"], [contract], 1);

        Assert.That(plan.Single().Contract.InstrumentId, Is.EqualTo("SA705"));
        Assert.That(plan.Single().Definition.Key.Symbol, Is.EqualTo("SA2705"));
        Assert.That(
            WorkerOptionsLoader.GetInstrumentQueryCandidates("SA2705"),
            Does.Contain("SA705"));
    }

    [Test]
    public void MatchesCzceContractOnlyForTheRequestedMonth()
    {
        var contract = Contract("SA705", "CZCE") with
        {
            Expiry = new DateOnly(2027, 5, 15)
        };

        Assert.Multiple(() =>
        {
            Assert.That(
                WorkerSubscriptionPlanner.Matches("SA2705", contract),
                Is.True);
            Assert.That(
                WorkerSubscriptionPlanner.Matches("SA705", contract),
                Is.True);
            Assert.That(
                WorkerSubscriptionPlanner.Matches("SA2605", contract),
                Is.False);
            Assert.That(
                WorkerSubscriptionPlanner.Matches("SA2609", contract),
                Is.False);
        });
    }

    private static CtpInstrument Contract(string instrument, string exchange) =>
        new(
            instrument,
            exchange,
            true,
            "Futures",
            1m,
            10,
            new DateOnly(2027, 1, 15));
}
