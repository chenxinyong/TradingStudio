using System.Globalization;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Aggregation;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Persistence.DuckDB;

internal static class Program
{
    private static async Task<int> Main(string[] arguments)
    {
        try
        {
            var values = Parse(arguments);
            var key = new InstrumentKey(
                values.GetValueOrDefault("market") ?? "CN",
                Require(values, "exchange"),
                Require(values, "product").ToUpperInvariant(),
                Require(values, "symbol").ToUpperInvariant(),
                SecurityType.Future,
                values.GetValueOrDefault("currency") ?? "CNY",
                DateOnly.ParseExact(
                    Require(values, "expiry"),
                    "yyyyMMdd",
                    CultureInfo.InvariantCulture));
            var catalog = new InstrumentCatalog();
            var definition = new InstrumentDefinition(
                InstrumentIdFactory.Create(key),
                key,
                decimal.Parse(
                    values.GetValueOrDefault("tick") ?? "1",
                    CultureInfo.InvariantCulture),
                decimal.Parse(
                    values.GetValueOrDefault("multiplier") ?? "1",
                    CultureInfo.InvariantCulture),
                1,
                null,
                null,
                ChinaFuturesSessions.CreateSessions(key.Exchange, key.Product));
            catalog.AddOrUpdate(definition);

            await using var store = new DuckDbRawMarketDataStore(
                Require(values, "database"));
            var start = MarketTime.FloorToMinute(DateTimeOffset.Parse(
                Require(values, "start"),
                CultureInfo.InvariantCulture));
            var end = MarketTime.FloorToMinute(DateTimeOffset.Parse(
                Require(values, "end"),
                CultureInfo.InvariantCulture));
            var rebuilder = new MinuteBarRebuilder(catalog, store, store);
            var result = await rebuilder.RebuildAsync(
                definition.Id,
                start,
                end,
                CancellationToken.None);
            var derivedRebuilder = new DerivedBarRebuilder(
                store,
                store,
                catalog);
            var tradingDays = new HashSet<DateOnly>();
            await foreach (var bar in store.ReadMinuteBarsAsync(
                definition.Id,
                start,
                end,
                CancellationToken.None))
            {
                tradingDays.Add(bar.TradingDay);
            }

            var derived = new List<MarketBar>();
            foreach (var tradingDay in tradingDays.OrderBy(day => day))
            {
                derived.AddRange(await derivedRebuilder.RebuildTradingDayAsync(
                    definition.Id,
                    tradingDay,
                    CancellationToken.None));
            }

            Console.WriteLine(
                $"Rebuild OK: raw={result.RawEventsRead}, duplicates=" +
                $"{result.DuplicateEventsSkipped}, bars={result.BarsReplaced}, " +
                $"derived={derived.Count}, instrument={definition.Id.Value}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Rebuild failed: {exception.Message}");
            return 1;
        }
    }

    private static Dictionary<string, string> Parse(string[] arguments)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < arguments.Length; index += 2)
        {
            if (!arguments[index].StartsWith("--", StringComparison.Ordinal) ||
                index + 1 >= arguments.Length)
            {
                throw new ArgumentException($"Invalid argument {arguments[index]}.");
            }

            result[arguments[index][2..]] = arguments[index + 1];
        }

        return result;
    }

    private static string Require(
        IReadOnlyDictionary<string, string> values,
        string key) =>
        values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Missing required --{key}.");
}
