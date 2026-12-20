using System.Globalization;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Archive.Parquet;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Lake.Cli;

/// <summary>
/// 将数据湖中指定 source 的 Tick 分区归一化到统一数据契约：
/// 按规范 Symbol 重新计算 InstrumentId；空档深度价量统一写 0/0；
/// 无成交时的累计成交额 null 统一写 0.0。
/// 金数源历史分区已符合该契约，迁移时不会产生变更；主要用于 live 分区。
/// </summary>
internal static class TickContractMigration
{
    public static async Task<int> RunAsync(
        string lakeRoot,
        string source,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lakeRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var catalog = await CoverageCatalogStore.LoadAsync(
            lakeRoot,
            cancellationToken);
        var store = new HistoricalTickParquetStore(lakeRoot);
        var entries = catalog.Entries
            .Where(entry =>
                string.Equals(entry.DataSet, "ticks", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.Source, source, StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.Exchange, StringComparer.Ordinal)
            .ThenBy(entry => entry.TradingDay, StringComparer.Ordinal)
            .ToArray();
        if (entries.Length == 0)
        {
            Console.WriteLine(
                $"No tick partitions found for source={source} lake={Path.GetFullPath(lakeRoot)}");
            return 0;
        }

        long totalRows = 0;
        var migrated = 0;
        var unchanged = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await store.ReadAsync(
                entry.RelativePath,
                cancellationToken);
            var changedRows = 0;
            foreach (var row in rows)
            {
                if (NormalizeRow(row))
                {
                    changedRows++;
                }
            }

            totalRows += rows.Count;
            if (changedRows == 0)
            {
                unchanged++;
                Console.WriteLine(
                    $"[{DateTime.Now:HH:mm:ss}] unchanged {entry.Source} " +
                    $"{entry.Exchange} {entry.TradingDay} rows={rows.Count}");
                continue;
            }

            Console.WriteLine(
                $"[{DateTime.Now:HH:mm:ss}] {(dryRun ? "would-migrate" : "migrate")} " +
                $"{entry.Source} {entry.Exchange} {entry.TradingDay} " +
                $"rows={rows.Count} changed={changedRows}");
            if (dryRun)
            {
                migrated++;
                continue;
            }

            var tradingDay = DateOnly.ParseExact(
                entry.TradingDay,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture);
            var updated = await store.WriteReplacementAsync(
                entry.Source,
                entry.Exchange,
                tradingDay,
                rows,
                cancellationToken);
            if (!await store.VerifyAsync(updated, cancellationToken))
            {
                throw new InvalidDataException(
                    $"迁移后校验失败：{updated.RelativePath}");
            }

            await CoverageCatalogStore.UpsertAsync(
                lakeRoot,
                [updated],
                cancellationToken);
            migrated++;
        }

        Console.WriteLine(
            $"Migration finished: source={source} entries={entries.Length} " +
            $"migrated={migrated} unchanged={unchanged} rows={totalRows} " +
            $"dryRun={dryRun}");
        return 0;
    }

    private static bool NormalizeRow(HistoricalTickRow row)
    {
        var changed = false;
        var key = new InstrumentKey(
            "CN",
            row.Exchange,
            row.Product,
            row.Symbol,
            SecurityType.Future,
            "CNY",
            null);
        var instrumentId = InstrumentIdFactory.Create(key).Value;
        if (row.InstrumentId != instrumentId)
        {
            row.InstrumentId = instrumentId;
            changed = true;
        }

        if (row.BidPrice1 is null) { row.BidPrice1 = 0m; changed = true; }
        if (row.BidSize1 is null) { row.BidSize1 = 0L; changed = true; }
        if (row.BidPrice2 is null) { row.BidPrice2 = 0m; changed = true; }
        if (row.BidSize2 is null) { row.BidSize2 = 0L; changed = true; }
        if (row.BidPrice3 is null) { row.BidPrice3 = 0m; changed = true; }
        if (row.BidSize3 is null) { row.BidSize3 = 0L; changed = true; }
        if (row.BidPrice4 is null) { row.BidPrice4 = 0m; changed = true; }
        if (row.BidSize4 is null) { row.BidSize4 = 0L; changed = true; }
        if (row.BidPrice5 is null) { row.BidPrice5 = 0m; changed = true; }
        if (row.BidSize5 is null) { row.BidSize5 = 0L; changed = true; }
        if (row.AskPrice1 is null) { row.AskPrice1 = 0m; changed = true; }
        if (row.AskSize1 is null) { row.AskSize1 = 0L; changed = true; }
        if (row.AskPrice2 is null) { row.AskPrice2 = 0m; changed = true; }
        if (row.AskSize2 is null) { row.AskSize2 = 0L; changed = true; }
        if (row.AskPrice3 is null) { row.AskPrice3 = 0m; changed = true; }
        if (row.AskSize3 is null) { row.AskSize3 = 0L; changed = true; }
        if (row.AskPrice4 is null) { row.AskPrice4 = 0m; changed = true; }
        if (row.AskSize4 is null) { row.AskSize4 = 0L; changed = true; }
        if (row.AskPrice5 is null) { row.AskPrice5 = 0m; changed = true; }
        if (row.AskSize5 is null) { row.AskSize5 = 0L; changed = true; }
        if (row.Turnover is null && row.Volume is null or 0)
        {
            row.Turnover = 0m;
            changed = true;
        }

        return changed;
    }
}
