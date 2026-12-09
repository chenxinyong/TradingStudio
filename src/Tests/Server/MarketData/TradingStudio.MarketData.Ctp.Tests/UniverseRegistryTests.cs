using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Worker;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class UniverseRegistryTests
{
    [Test]
    public void RoundTripsAndComputesUniverseDiff()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Universe.Tests",
            Guid.NewGuid().ToString("N"),
            "futures.json");
        var registry = new UniverseRegistry();
        var first = Contract("rb2701", "SHFE", priceTick: 1m);
        var second = Contract("au2702", "SHFE", priceTick: 0.02m);
        registry.Save(path, [first, second]);

        var loaded = registry.Load(path);
        var diff = UniverseRegistry.Diff(
            loaded,
            [
                first with { PriceTick = 2m },
                Contract("m2701", "DCE", priceTick: 1m)
            ]);

        Assert.Multiple(() =>
        {
            Assert.That(loaded, Has.Count.EqualTo(2));
            Assert.That(diff.Added, Is.EqualTo(1));
            Assert.That(diff.Removed, Is.EqualTo(1));
            Assert.That(diff.MetadataChanged, Is.EqualTo(1));
            Assert.That(
                diff.Changes.Any(change =>
                    change.Kind == UniverseChangeKind.Added &&
                    change.Contract.InstrumentId == "m2701"),
                Is.True);
        });
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
    }

    private static CtpInstrument Contract(
        string instrument,
        string exchange,
        decimal priceTick) =>
        new(
            instrument,
            exchange,
            true,
            "Futures",
            priceTick,
            10,
            new DateOnly(2027, 1, 15));
}
