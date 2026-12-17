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
    public void FrontPoolRotatesShardsAndReconnectGenerations()
    {
        var pool = new CtpMdFrontPool(
            ["tcp://md-a:18000", "tcp://md-b:18000"]);

        Assert.Multiple(() =>
        {
            Assert.That(pool.GetFront(0, 1), Is.EqualTo("tcp://md-a:18000"));
            Assert.That(pool.GetFront(1, 1), Is.EqualTo("tcp://md-b:18000"));
            Assert.That(pool.GetFront(2, 1), Is.EqualTo("tcp://md-a:18000"));
            Assert.That(pool.GetFront(0, 2), Is.EqualTo("tcp://md-b:18000"));
            Assert.That(pool.GetFront(1, 2), Is.EqualTo("tcp://md-a:18000"));
        });
    }

    [Test]
    public void FrontPoolRejectsEmptyAddresses()
    {
        Assert.Throws<ArgumentException>(() =>
            new CtpMdFrontPool([" ", string.Empty]));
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
