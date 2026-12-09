using System.Globalization;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Archive.Parquet;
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
                Require(values, "exchange").ToUpperInvariant(),
                Require(values, "product").ToUpperInvariant(),
                Require(values, "symbol").ToUpperInvariant(),
                SecurityType.Future,
                values.GetValueOrDefault("currency") ?? "CNY",
                DateOnly.ParseExact(
                    Require(values, "expiry"),
                    "yyyyMMdd",
                    CultureInfo.InvariantCulture));
            var instrument = InstrumentIdFactory.Create(key);
            var tradingDay = DateOnly.ParseExact(
                Require(values, "trading-day"),
                "yyyyMMdd",
                CultureInfo.InvariantCulture);
            var start = DateTimeOffset.Parse(
                Require(values, "start"),
                CultureInfo.InvariantCulture);
            var end = DateTimeOffset.Parse(
                Require(values, "end"),
                CultureInfo.InvariantCulture);
            if (start >= end)
            {
                throw new ArgumentException("The start time must be before the end time.");
            }

            await using var store =
                new DuckDbRawMarketDataStore(Require(values, "database"));
            var archive = new ParquetArchive(
                Require(values, "archive"),
                values.GetValueOrDefault("writer") ?? "market-data-parquet-1");
            var raw = new List<RawMarketDataRecord>();
            await foreach (var record in store.ReplayAsync(
                instrument,
                start,
                end,
                CancellationToken.None))
            {
                raw.Add(record);
            }

            var partitions = 0;
            long rawRows = 0;
            if (raw.Count > 0)
            {
                var entry = await archive.WriteRawAsync(
                    tradingDay,
                    raw,
                    CancellationToken.None);
                partitions++;
                rawRows = entry.RowCount;
            }

            var bars = new List<MarketBar>();
            await foreach (var bar in store.ReadMinuteBarsAsync(
                instrument,
                start,
                end,
                CancellationToken.None))
            {
                bars.Add(bar);
            }

            foreach (var resolution in new[]
            {
                BarResolution.ThreeMinutes,
                BarResolution.FiveMinutes,
                BarResolution.FifteenMinutes,
                BarResolution.ThirtyMinutes,
                BarResolution.Hour,
                BarResolution.Day
            })
            {
                await foreach (var bar in store.ReadDerivedBarsAsync(
                    instrument,
                    resolution,
                    start,
                    end,
                    CancellationToken.None))
                {
                    bars.Add(bar);
                }
            }

            var barEntries = await archive.WriteBarsAsync(
                bars,
                CancellationToken.None);
            partitions += barEntries.Count;
            if (partitions == 0)
            {
                throw new InvalidOperationException(
                    "No raw events or bars were found in the requested range.");
            }

            if (!await archive.VerifyAsync(CancellationToken.None))
            {
                throw new InvalidDataException("Archive checksum verification failed.");
            }

            Console.WriteLine(
                $"Archive OK: raw={rawRows}, bars={bars.Count}, " +
                $"partitions={partitions}, root={Path.GetFullPath(Require(values, "archive"))}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Archive failed: {exception.Message}");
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
        values.TryGetValue(key, out var value) &&
        !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Missing required --{key}.");
}
