using System.Globalization;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Core;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class InstrumentIdentityTests
{
    [TestCase("SHFE", "RB", "RB2701", 610283847)]
    [TestCase("DCE", "M", "M2701", 2099467314)]
    [TestCase("CZCE", "MA", "MA2701", 892664988)]
    public void CanonicalSymbolExpiryMatchesHistoricalIdentity(
        string exchange,
        string product,
        string symbol,
        int expectedId)
    {
        var key = new InstrumentKey(
            "CN",
            exchange,
            product,
            symbol,
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, 1, 14));

        Assert.That(
            InstrumentIdFactory.Create(key).Value,
            Is.EqualTo(expectedId));
    }

    [Test]
    public void ActualExpiryDateDoesNotChangeIdentity()
    {
        var actualExpiry = new InstrumentKey(
            "CN",
            "CZCE",
            "MA",
            "MA2701",
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, 1, 14));
        var canonicalExpiry = new InstrumentKey(
            "CN",
            "CZCE",
            "MA",
            "MA2701",
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, 1, 15));

        Assert.That(
            InstrumentIdFactory.Create(actualExpiry),
            Is.EqualTo(InstrumentIdFactory.Create(canonicalExpiry)));
    }

    [Test]
    public void CtpMapperMatchesHistoricalIdentityForCzceThreeDigitSymbol()
    {
        var mapper = new CtpSymbolMapper(new InstrumentCatalog());
        var definition = mapper.Map(new CtpInstrument(
            "MA701",
            "CZCE",
            true,
            "Futures",
            1m,
            10,
            new DateOnly(2027, 1, 14)));

        Assert.Multiple(() =>
        {
            Assert.That(definition.Key.Symbol, Is.EqualTo("MA2701"));
            Assert.That(definition.Id.Value, Is.EqualTo(892664988));
            Assert.That(
                definition.Key.Expiry,
                Is.EqualTo(new DateOnly(2027, 1, 14)));
        });
    }

    [Test]
    public void SymbolWithoutContractMonthFallsBackToExpiry()
    {
        var key = new InstrumentKey(
            "CN",
            "SHFE",
            "XX",
            "XX",
            SecurityType.Future,
            "CNY",
            DateOnly.ParseExact("20270315", "yyyyMMdd", CultureInfo.InvariantCulture));

        Assert.That(InstrumentIdFactory.Create(key).Value, Is.GreaterThan(0));
    }
}
