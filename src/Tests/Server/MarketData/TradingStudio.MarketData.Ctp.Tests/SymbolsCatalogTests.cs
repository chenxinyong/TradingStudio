using System.Text.Json;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class SymbolsCatalogTests
{
    [Test]
    public void CatalogHasUniqueProductsAndValidExchanges()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(
                Path.Combine(
                    AppContext.BaseDirectory,
                    "data",
                    "symbols.json")));
        var symbols = document.RootElement
            .GetProperty("symbols")
            .EnumerateArray()
            .ToArray();
        var allowedExchanges = new HashSet<string>(
            ["SHFE", "INE", "DCE", "CZCE", "CFFEX", "GFEX"],
            StringComparer.Ordinal);

        Assert.That(symbols, Is.Not.Empty);
        Assert.Multiple(() =>
        {
            foreach (var symbol in symbols)
            {
                var exchange = symbol.GetProperty("exchange").GetString();
                var code = symbol.GetProperty("code").GetString();
                var hours = symbol.GetProperty("tradingHours").GetString();
                Assert.That(exchange, Is.Not.Null.And.Not.Empty);
                Assert.That(allowedExchanges.Contains(exchange!), Is.True);
                Assert.That(code, Is.Not.Null.And.Not.Empty);
                Assert.That(hours, Is.Not.Null.And.Not.Empty);
                Assert.That(
                    hours!.Contains("夜盘:21:00-23:00") ||
                    hours.Contains("夜盘:21:00-01:00") ||
                    hours.Contains("夜盘:21:00-02:30") ||
                    !hours.Contains("夜盘"),
                    Is.True);
            }
        });

        var duplicates = symbols
            .GroupBy(
                symbol => (
                    symbol.GetProperty("exchange").GetString(),
                    symbol.GetProperty("code").GetString()))
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        Assert.That(duplicates, Is.Empty);
    }

    [TestCase("SHFE", "ss", "21:00-01:00")]
    [TestCase("SHFE", "ao", "21:00-01:00")]
    [TestCase("INE", "lu", "21:00-23:00")]
    [TestCase("DCE", "c", "21:00-23:00")]
    [TestCase("DCE", "cs", "21:00-23:00")]
    public void KnownNightSessionsMatchExchangeRules(
        string exchange,
        string code,
        string expectedNight)
    {
        var symbol = Find(exchange, code);

        Assert.That(
            symbol.GetProperty("tradingHours").GetString(),
            Does.Contain(expectedNight));
    }

    [TestCase("INE", "ec")]
    [TestCase("CZCE", "PK")]
    [TestCase("CZCE", "UR")]
    [TestCase("CZCE", "SF")]
    [TestCase("CZCE", "SM")]
    public void KnownDayOnlyProductsHaveNoNightSession(
        string exchange,
        string code)
    {
        var symbol = Find(exchange, code);

        Assert.That(
            symbol.GetProperty("tradingHours").GetString(),
            Does.Not.Contain("夜盘"));
    }

    [Test]
    public void PolysiliconBelongsToGfexOnly()
    {
        Assert.DoesNotThrow(() => Find("GFEX", "ps"));
        Assert.Throws<InvalidOperationException>(() => Find("CZCE", "ps"));
    }

    private static JsonElement Find(string exchange, string code)
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(
                Path.Combine(
                    AppContext.BaseDirectory,
                    "data",
                    "symbols.json")));
        var symbol = document.RootElement
            .GetProperty("symbols")
            .EnumerateArray()
            .SingleOrDefault(item =>
                string.Equals(
                    item.GetProperty("exchange").GetString(),
                    exchange,
                    StringComparison.Ordinal) &&
                string.Equals(
                    item.GetProperty("code").GetString(),
                    code,
                    StringComparison.Ordinal));
        return symbol.ValueKind == JsonValueKind.Undefined
            ? throw new InvalidOperationException(
                $"未找到 {exchange}/{code}。")
            : symbol.Clone();
    }
}
