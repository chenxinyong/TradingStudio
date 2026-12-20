using System.Globalization;
using System.Security.Cryptography;
using Parquet;
using Parquet.Serialization;

namespace TradingStudio.MarketData.Archive.Parquet;

/// <summary>
/// 统一数据湖 ticks 分区写入/读取/校验。路径格式：
/// ticks/source={source}/exchange={exchange}/trading_day={yyyy-MM-dd}/ticks.parquet
/// </summary>
public sealed class HistoricalTickParquetStore
{
    public const int CurrentSchemaVersion = 1;

    private static readonly ParquetOptions Options = new()
    {
        CompressionMethod = CompressionMethod.Zstd
    };

    private readonly string _root;
    private readonly string _writerVersion;

    public HistoricalTickParquetStore(
        string lakeRoot,
        string writerVersion = "market-data-lake-1")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lakeRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(writerVersion);
        _root = Path.GetFullPath(lakeRoot);
        _writerVersion = writerVersion;
    }

    public string Root => _root;

    public static string RelativePath(
        string source,
        string exchange,
        DateOnly tradingDay) =>
        string.Join(
            '/',
            "ticks",
            $"source={source}",
            $"exchange={exchange}",
            $"trading_day={tradingDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
            "ticks.parquet");

    public string Resolve(string relativePath) =>
        Path.GetFullPath(
            Path.Combine(
                _root,
                relativePath.Replace('/', Path.DirectorySeparatorChar)));

    public async ValueTask<CoverageEntry> WriteAsync(
        string source,
        string exchange,
        DateOnly tradingDay,
        IReadOnlyCollection<HistoricalTickRow> rows,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(exchange);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            throw new ArgumentException(
                "历史 Tick 分区至少需要一行数据。",
                nameof(rows));
        }

        var normalizedSource = source.Trim();
        var normalizedExchange = exchange.Trim().ToUpperInvariant();
        var relativePath = RelativePath(
            normalizedSource,
            normalizedExchange,
            tradingDay);
        var path = Resolve(relativePath);

        // 同一交易日可能包含夜盘和日盘两个采集会话（例如 source=live），
        // 写入前与已有分区合并而不是覆盖；同一 (instrument, exchange_time,
        // sequence) 视为同一快照，重复写入以最新数据为准。
        IReadOnlyCollection<HistoricalTickRow> merged = rows;
        if (File.Exists(path))
        {
            var existing = await ReadAsync(relativePath, cancellationToken);
            var byKey = new Dictionary<
                (long InstrumentId, DateTime ExchangeTimeUtc, long Sequence),
                HistoricalTickRow>(existing.Count + rows.Count);
            foreach (var row in existing)
            {
                byKey[RowKey(row)] = row;
            }

            foreach (var row in rows)
            {
                byKey[RowKey(row)] = row;
            }

            merged = byKey.Values.ToArray();
        }

        var ordered = merged
            .OrderBy(row => row.InstrumentId)
            .ThenBy(row => row.ExchangeTimeUtc)
            .ThenBy(row => row.Sequence)
            .ToArray();
        return await WriteOrderedAsync(
            normalizedSource,
            normalizedExchange,
            tradingDay,
            relativePath,
            path,
            ordered,
            cancellationToken);
    }

    /// <summary>
    /// 用给定行整体替换已有分区（不合并），用于数据契约迁移命令。
    /// </summary>
    public async ValueTask<CoverageEntry> WriteReplacementAsync(
        string source,
        string exchange,
        DateOnly tradingDay,
        IReadOnlyCollection<HistoricalTickRow> rows,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(exchange);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            throw new ArgumentException(
                "历史 Tick 分区至少需要一行数据。",
                nameof(rows));
        }

        var normalizedSource = source.Trim();
        var normalizedExchange = exchange.Trim().ToUpperInvariant();
        var relativePath = RelativePath(
            normalizedSource,
            normalizedExchange,
            tradingDay);
        var ordered = rows
            .OrderBy(row => row.InstrumentId)
            .ThenBy(row => row.ExchangeTimeUtc)
            .ThenBy(row => row.Sequence)
            .ToArray();
        return await WriteOrderedAsync(
            normalizedSource,
            normalizedExchange,
            tradingDay,
            relativePath,
            Resolve(relativePath),
            ordered,
            cancellationToken);
    }

    private async ValueTask<CoverageEntry> WriteOrderedAsync(
        string normalizedSource,
        string normalizedExchange,
        DateOnly tradingDay,
        string relativePath,
        string path,
        HistoricalTickRow[] ordered,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        var metadata = new Dictionary<string, string>
        {
            ["market_data.schema_version"] =
                CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture),
            ["market_data.writer_version"] = _writerVersion,
            ["market_data.source"] = normalizedSource,
            ["market_data.exchange"] = normalizedExchange,
            ["market_data.trading_day"] =
                tradingDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        };
        try
        {
            await ParquetSerializer.SerializeAsync(
                ordered,
                temp,
                Options,
                metadata,
                cancellationToken);
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }

        var info = new FileInfo(path);
        var first = ordered.Min(row => row.ExchangeTimeUtc);
        var last = ordered.Max(row => row.ExchangeTimeUtc);
        return new CoverageEntry(
            normalizedSource,
            normalizedExchange,
            tradingDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "ticks",
            relativePath,
            ordered.Length,
            info.Length,
            await HashAsync(path, cancellationToken),
            ordered.Select(row => row.InstrumentId).Distinct().Count(),
            new DateTimeOffset(first, TimeSpan.Zero),
            new DateTimeOffset(last, TimeSpan.Zero),
            CurrentSchemaVersion,
            DateTimeOffset.UtcNow);
    }

    public async ValueTask<IReadOnlyList<HistoricalTickRow>> ReadAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var path = Resolve(relativePath);
        var result = await ParquetSerializer.DeserializeAsync<HistoricalTickRow>(
            path,
            cancellationToken: cancellationToken);
        return result.Data.ToArray();
    }

    public async ValueTask<bool> VerifyAsync(
        CoverageEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var path = Resolve(entry.RelativePath);
        if (!File.Exists(path) ||
            new FileInfo(path).Length != entry.ByteCount)
        {
            return false;
        }

        return string.Equals(
            await HashAsync(path, cancellationToken),
            entry.Sha256,
            StringComparison.OrdinalIgnoreCase);
    }

    private static (long InstrumentId, DateTime ExchangeTimeUtc, long Sequence)
        RowKey(HistoricalTickRow row) =>
        (row.InstrumentId, row.ExchangeTimeUtc, row.Sequence);

    private static async ValueTask<string> HashAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash);
    }
}
