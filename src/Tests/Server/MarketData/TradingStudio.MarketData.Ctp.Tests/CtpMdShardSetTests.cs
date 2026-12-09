using TradingStudio.MarketData.Adapters.Ctp;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class CtpMdShardSetTests
{
    [Test]
    public void RoutesCaseVariantInstrumentToTheSameShard()
    {
        var upper = CtpMdShardSet.GetShardIndex("RB2701", 4);
        var lower = CtpMdShardSet.GetShardIndex("rb2701", 4);

        Assert.That(lower, Is.EqualTo(upper));
    }

    [Test]
    public void RoutesAcrossAllShards()
    {
        var shards = Enumerable
            .Range(1, 200)
            .Select(index => CtpMdShardSet.GetShardIndex($"rb{index:D4}", 4))
            .Distinct()
            .Order()
            .ToArray();

        Assert.That(shards, Is.EquivalentTo([0, 1, 2, 3]));
    }
}
