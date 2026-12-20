using System.Text.Json;

namespace TradingStudio.MarketData.Archive.Parquet;

public sealed record CoverageEntry(
    string Source,
    string Exchange,
    string TradingDay,
    string DataSet,
    string RelativePath,
    long RowCount,
    long ByteCount,
    string Sha256,
    int InstrumentCount,
    DateTimeOffset FirstExchangeTime,
    DateTimeOffset LastExchangeTime,
    int SchemaVersion,
    DateTimeOffset ImportedAt);

public sealed record CoverageCatalog(
    int CatalogVersion,
    DateTimeOffset UpdatedAt,
    List<CoverageEntry> Entries);

/// <summary>
/// 统一数据湖覆盖率清单：记录每个 source/exchange/trading_day 的 Parquet 文件、
/// 行数、大小、校验和和时间范围。
/// </summary>
public static class CoverageCatalogStore
{
    private const int CurrentVersion = 1;
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(60);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static string GetPath(string lakeRoot) =>
        Path.Combine(Path.GetFullPath(lakeRoot), "catalog", "coverage.json");

    /// <summary>
    /// 跨进程写入互斥锁文件。历史导入与实时归档会并发更新覆盖率清单，
    /// 所有读改写操作必须先独占该锁文件。
    /// </summary>
    public static string GetLockPath(string lakeRoot) =>
        GetPath(lakeRoot) + ".lock";

    public static async ValueTask<CoverageCatalog> LoadAsync(
        string lakeRoot,
        CancellationToken cancellationToken = default)
    {
        var path = GetPath(lakeRoot);
        if (!File.Exists(path))
        {
            return new CoverageCatalog(
                CurrentVersion,
                DateTimeOffset.UtcNow,
                []);
        }

        await using var stream = File.OpenRead(path);
        var catalog = await JsonSerializer.DeserializeAsync<CoverageCatalog>(
            stream,
            JsonOptions,
            cancellationToken);
        return catalog ?? new CoverageCatalog(
            CurrentVersion,
            DateTimeOffset.UtcNow,
            []);
    }

    public static async ValueTask SaveAsync(
        string lakeRoot,
        CoverageCatalog catalog,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        await using var lease = await AcquireLockAsync(
            lakeRoot,
            cancellationToken);
        await SaveUnlockedAsync(lakeRoot, catalog, cancellationToken);
    }

    public static async ValueTask UpsertAsync(
        string lakeRoot,
        IReadOnlyCollection<CoverageEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
        {
            return;
        }

        await using var lease = await AcquireLockAsync(
            lakeRoot,
            cancellationToken);
        var catalog = await LoadAsync(lakeRoot, cancellationToken);
        var keys = entries
            .Select(entry => Key(entry))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var updated = catalog.Entries
            .Where(entry => !keys.Contains(Key(entry)))
            .Concat(entries)
            .OrderBy(entry => entry.Source, StringComparer.Ordinal)
            .ThenBy(entry => entry.Exchange, StringComparer.Ordinal)
            .ThenBy(entry => entry.TradingDay, StringComparer.Ordinal)
            .ThenBy(entry => entry.DataSet, StringComparer.Ordinal)
            .ToList();
        await SaveUnlockedAsync(
            lakeRoot,
            new CoverageCatalog(
                CurrentVersion,
                DateTimeOffset.UtcNow,
                updated),
            cancellationToken);
    }

    private static async ValueTask SaveUnlockedAsync(
        string lakeRoot,
        CoverageCatalog catalog,
        CancellationToken cancellationToken)
    {
        var path = GetPath(lakeRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    catalog,
                    JsonOptions,
                    cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static async ValueTask<FileStream> AcquireLockAsync(
        string lakeRoot,
        CancellationToken cancellationToken)
    {
        var lockPath = GetLockPath(lakeRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        var deadline = DateTime.UtcNow + LockTimeout;
        var delay = TimeSpan.FromMilliseconds(20);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(delay, cancellationToken);
                var next = TimeSpan.FromMilliseconds(delay.TotalMilliseconds * 1.5);
                delay = next > TimeSpan.FromMilliseconds(250)
                    ? TimeSpan.FromMilliseconds(250)
                    : next;
            }
            catch (IOException exception)
            {
                throw new TimeoutException(
                    $"获取覆盖率清单锁超时（{LockTimeout.TotalSeconds:0} 秒）：" +
                    $"{lockPath}。",
                    exception);
            }
        }
    }

    private static string Key(CoverageEntry entry) =>
        $"{entry.Source}|{entry.Exchange}|{entry.TradingDay}|{entry.DataSet}";
}
