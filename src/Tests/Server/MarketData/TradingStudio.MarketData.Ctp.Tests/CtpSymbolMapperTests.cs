using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class CtpSymbolMapperTests
{
    [TestCase("SHFE", "rb2701", "RB", "rb2701")]
    [TestCase("SHFE", "au2702", "AU", "au2702")]
    [TestCase("DCE", "m2703", "M", "m2703")]
    public void MapsRepresentativeFutures(
        string exchange,
        string rawSymbol,
        string product,
        string expectedSymbol)
    {
        var catalog = new InstrumentCatalog();
        var mapper = new CtpSymbolMapper(catalog);
        var definition = mapper.Map(CreateInstrument(exchange, rawSymbol));

        Assert.Multiple(() =>
        {
            Assert.That(definition.Key.Market, Is.EqualTo("CN"));
            Assert.That(definition.Key.Exchange, Is.EqualTo(exchange));
            Assert.That(definition.Key.Product, Is.EqualTo(product));
            Assert.That(definition.Key.Symbol, Is.EqualTo(expectedSymbol.ToUpperInvariant()));
            Assert.That(definition.Key.SecurityType, Is.EqualTo(SecurityType.Future));
        });
    }

    [TestCase("SA705", "SA2705")]
    [TestCase("SA2705", "SA2705")]
    public void NormalizesCzceThreeAndFourDigitSymbols(
        string rawSymbol,
        string expected)
    {
        var catalog = new InstrumentCatalog();
        var mapper = new CtpSymbolMapper(catalog);

        var first = mapper.Map(CreateInstrument("CZCE", rawSymbol));

        Assert.That(first.Key.Symbol, Is.EqualTo(expected));
        Assert.That(
            catalog.TryGetSupplierMapping("ctp", "czce", rawSymbol, out var mapped),
            Is.True);
        Assert.That(mapped.Key.Symbol, Is.EqualTo(expected));
    }

    [Test]
    public void StableIdentifierSurvivesNewCatalogInstance()
    {
        var instrument = CreateInstrument("SHFE", "rb2701");
        var first = new CtpSymbolMapper(new InstrumentCatalog()).Map(instrument);
        var second = new CtpSymbolMapper(new InstrumentCatalog()).Map(instrument);

        Assert.That(second.Id, Is.EqualTo(first.Id));
    }

    private static CtpInstrument CreateInstrument(string exchange, string instrumentId)
    {
        var month = int.Parse(
            instrumentId[^2..],
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture);
        return new CtpInstrument(
            instrumentId,
            exchange,
            true,
            "Futures",
            1m,
            10,
            new DateOnly(2027, month, 15));
    }
}
