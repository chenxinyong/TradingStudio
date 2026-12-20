using System.Globalization;
using System.Text.Json;
using TradingStudio.MarketData.Archive.Parquet;
using TradingStudio.MarketData.Lake.Cli;
using TradingStudio.MarketData.Persistence.DuckDB;

internal static class Program
{
    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        try
        {
            var command = args[0].ToLowerInvariant();
            var values = Parse(args.Skip(1));
            return command switch
            {
                "archive-live" => await ArchiveLiveAsync(values),
                "import-jinshuyuan" => await ImportJinshuyuanAsync(values),
                "migrate-tick-contract" => await MigrateTickContractAsync(values),
                "coverage" => await CoverageAsync(values),
                "verify" => await VerifyAsync(values),
                "help" or "--help" or "-h" => Help(),
                _ => Unknown(command)
            };
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static async Task<int> ArchiveLiveAsync(Dictionary<string, string> values)
    {
        var database = Require(values, "database");
        var lake = Require(values, "lake");
        var tradingDay = DateOnly.ParseExact(
            Require(values, "trading-day"),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture);
        var source = values.GetValueOrDefault("source") ?? "live";
        var exchange = values.GetValueOrDefault("exchange");
        var start = values.TryGetValue("start", out var startText)
            ? DateTimeOffset.Parse(
                startText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind)
            : new DateTimeOffset(
                tradingDay.AddDays(-1).ToDateTime(new TimeOnly(20, 45)),
                ChinaOffset);
        var end = values.TryGetValue("end", out var endText)
            ? DateTimeOffset.Parse(
                endText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind)
            : new DateTimeOffset(
                tradingDay.AddDays(1).ToDateTime(TimeOnly.MinValue),
                ChinaOffset);

        await using var store = new DuckDbRawMarketDataStore(database);
        await store.OpenAsync(CancellationToken.None);
        var archiver = new LiveTickArchiver(store, store, lake);
        var entries = await archiver.ArchiveAsync(
            tradingDay,
            start,
            end,
            source,
            exchange,
            CancellationToken.None);
        Console.WriteLine(
            $"Archived tradingDay={tradingDay:yyyy-MM-dd} source={source} " +
            $"range=[{start:O}, {end:O}) entries={entries.Count} " +
            $"rows={entries.Sum(entry => entry.RowCount)}");
        foreach (var entry in entries)
        {
            Console.WriteLine(
                $"  {entry.Exchange} rows={entry.RowCount} " +
                $"bytes={entry.ByteCount} sha256={entry.Sha256[..12]}... " +
                $"{entry.RelativePath}");
        }

        return 0;
    }

    private static async Task<int> ImportJinshuyuanAsync(
        Dictionary<string, string> values)
    {
        var source = Require(values, "source");
        var lake = Require(values, "lake");
        var from = values.GetValueOrDefault("from") ?? "2026-01";
        var to = values.GetValueOrDefault("to") ?? "2026-06";
        var passwordEnv = values.GetValueOrDefault("password-env")
            ?? "JINSHUYUAN_PASSWORD";
        var password = Environment.GetEnvironmentVariable(passwordEnv);
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException(
                $"缺少环境变量 {passwordEnv}（金数源归档密码）。");
        }

        var sevenZip = values.GetValueOrDefault("seven-zip")
            ?? @"C:\Program Files\7-Zip\7z.exe";
        var temp = values.GetValueOrDefault("temp")
            ?? Path.Combine(Path.GetTempPath(), "TradingStudio.Jinshuyuan");
        var maxDays = values.TryGetValue("max-days", out var maxText)
            ? int.Parse(maxText, CultureInfo.InvariantCulture)
            : 0;
        var importer = new JinshuyuanImporter(
            source,
            lake,
            password,
            sevenZip,
            temp,
            maxDays);
        return await importer.RunAsync(
            from,
            to,
            CancellationToken.None);
    }

    private static async Task<int> MigrateTickContractAsync(
        Dictionary<string, string> values)
    {
        var lake = Require(values, "lake");
        var source = values.GetValueOrDefault("source") ?? "live";
        var dryRun = values.ContainsKey("dry-run");
        return await TickContractMigration.RunAsync(
            lake,
            source,
            dryRun,
            CancellationToken.None);
    }

    private static async Task<int> CoverageAsync(Dictionary<string, string> values)
    {
        var lake = Require(values, "lake");
        var catalog = await CoverageCatalogStore.LoadAsync(lake);
        var entries = catalog.Entries.AsEnumerable();
        if (values.TryGetValue("source", out var source))
        {
            entries = entries.Where(entry => string.Equals(
                entry.Source,
                source,
                StringComparison.OrdinalIgnoreCase));
        }

        if (values.TryGetValue("trading-day", out var tradingDay))
        {
            entries = entries.Where(entry => string.Equals(
                entry.TradingDay,
                tradingDay,
                StringComparison.OrdinalIgnoreCase));
        }

        var selected = entries.ToArray();
        if (values.ContainsKey("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(
                selected,
                new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        Console.WriteLine(
            $"lake={Path.GetFullPath(lake)} entries={selected.Length}");
        Console.WriteLine("source\texchange\ttradingDay\tdataSet\trows\tbytes\tinstruments\tpath");
        foreach (var entry in selected)
        {
            Console.WriteLine(
                $"{entry.Source}\t{entry.Exchange}\t{entry.TradingDay}\t" +
                $"{entry.DataSet}\t{entry.RowCount}\t{entry.ByteCount}\t" +
                $"{entry.InstrumentCount}\t{entry.RelativePath}");
        }

        return 0;
    }

    private static async Task<int> VerifyAsync(Dictionary<string, string> values)
    {
        var lake = Require(values, "lake");
        var catalog = await CoverageCatalogStore.LoadAsync(lake);
        var store = new HistoricalTickParquetStore(lake);
        var failures = 0;
        foreach (var entry in catalog.Entries)
        {
            if (await store.VerifyAsync(entry))
            {
                Console.WriteLine($"OK   {entry.RelativePath}");
            }
            else
            {
                failures++;
                Console.WriteLine($"FAIL {entry.RelativePath}");
            }
        }

        Console.WriteLine(
            $"Verified entries={catalog.Entries.Count} failures={failures}");
        return failures == 0 ? 0 : 1;
    }

    private static Dictionary<string, string> Parse(IEnumerable<string> args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var current = new Queue<string>(args);
        while (current.Count > 0)
        {
            var arg = current.Dequeue();
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"无法解析参数：{arg}");
            }

            var key = arg[2..];
            if (current.Count == 0 || current.Peek().StartsWith("--", StringComparison.Ordinal))
            {
                values[key] = "true";
                continue;
            }

            values[key] = current.Dequeue();
        }

        return values;
    }

    private static string Require(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ArgumentException($"缺少必需参数：--{key}");

    private static int Help()
    {
        PrintUsage();
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"未知命令：{command}");
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            Usage:
              TradingStudio.MarketData.Lake.Cli archive-live --database <duckdb> --lake <root> --trading-day yyyy-MM-dd [--start iso] [--end iso] [--source live] [--exchange SHFE]
              TradingStudio.MarketData.Lake.Cli import-jinshuyuan --source <dir> --lake <root> --from yyyy-MM --to yyyy-MM [--password-env JINSHUYUAN_PASSWORD] [--max-days n]
              TradingStudio.MarketData.Lake.Cli migrate-tick-contract --lake <root> [--source live] [--dry-run]
              TradingStudio.MarketData.Lake.Cli coverage --lake <root> [--source live] [--trading-day yyyy-MM-dd] [--json]
              TradingStudio.MarketData.Lake.Cli verify --lake <root>
            """);
    }
}
