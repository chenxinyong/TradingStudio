using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using TradingStudio.MarketData.Abstractions;
using Parquet;
using Parquet.Serialization;

namespace TradingStudio.MarketData.Archive.Parquet;

public sealed class ParquetArchive
{
    public const int ArchiveSchemaVersion = 1;

    private static readonly ParquetOptions Options = new()
    {
        CompressionMethod = CompressionMethod.Zstd
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _root;
    private readonly string _writerVersion;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ParquetArchive(string root, string writerVersion = "market-data-parquet-1")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(writerVersion);
        _root = Path.GetFullPath(root);
        _writerVersion = writerVersion;
    }

    public async ValueTask<ParquetArchiveEntry> WriteRawAsync(
        DateOnly tradingDay,
        IReadOnlyCollection<RawMarketDataRecord> records,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            throw new ArgumentException("至少需要一条 Raw 记录。", nameof(records));
        }

        var instruments = records
            .Select(record => record.Event.Header.Instrument.Value)
            .Distinct()
            .ToArray();
        if (instruments.Length != 1)
        {
            throw new ArgumentException(
                "一个 Raw 分区只能包含一个合约。",
                nameof(records));
        }

        var rows = records
            .OrderBy(record => record.Event.Header.ExchangeTime)
            .ThenBy(record => record.Event.Header.Sequence)
            .ThenBy(record => EventOrder(record.Event.Header.Kind))
            .Select(ToRow)
            .ToArray();
        var relativePath = PartitionPath(
            "raw",
            tradingDay,
            instruments[0],
            null);
        var adapterVersion = records
            .Select(record => record.SourceAdapterVersion)
            .Distinct(StringComparer.Ordinal)
            .Single();
        return await WritePartitionAsync(
            relativePath,
            rows,
            "raw",
            instruments[0],
            tradingDay,
            null,
            adapterVersion,
            cancellationToken);
    }

    public async ValueTask<IReadOnlyList<ParquetArchiveEntry>> WriteBarsAsync(
        IReadOnlyCollection<MarketBar> bars,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bars);
        var result = new List<ParquetArchiveEntry>();
        foreach (var partition in bars.GroupBy(bar => (
            bar.Instrument.Value,
            bar.TradingDay,
            bar.Resolution)))
        {
            var rows = partition
                .OrderBy(bar => bar.Start)
                .Select(ToRow)
                .ToArray();
            var relativePath = PartitionPath(
                "bars",
                partition.Key.TradingDay,
                partition.Key.Value,
                partition.Key.Resolution.ToString());
            result.Add(await WritePartitionAsync(
                relativePath,
                rows,
                "bars",
                partition.Key.Value,
                partition.Key.TradingDay,
                partition.Key.Resolution.ToString(),
                "neutral",
                cancellationToken));
        }

        return result;
    }

    public async ValueTask<IReadOnlyList<RawMarketDataRecord>> ReadRawAsync(
        string relativePath,
        CancellationToken cancellationToken)
    {
        var path = Resolve(relativePath);
        var result = await ParquetSerializer.DeserializeAsync<ParquetRawEventRow>(
            path,
            Options,
            cancellationToken: cancellationToken);
        return result.Data.Select(FromRow).ToArray();
    }

    public async ValueTask<IReadOnlyList<MarketBar>> ReadBarsAsync(
        string relativePath,
        CancellationToken cancellationToken)
    {
        var path = Resolve(relativePath);
        var result = await ParquetSerializer.DeserializeAsync<ParquetBarRow>(
            path,
            Options,
            cancellationToken: cancellationToken);
        return result.Data.Select(FromRow).ToArray();
    }

    public async ValueTask<ParquetArchiveCatalog> ReadCatalogAsync(
        CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(Path.Combine(_root, "archive-catalog.json"));
        return await JsonSerializer.DeserializeAsync<ParquetArchiveCatalog>(
                stream,
                JsonOptions,
                cancellationToken)
            ?? throw new InvalidDataException("归档目录为空。");
    }

    public async ValueTask<bool> VerifyAsync(CancellationToken cancellationToken)
    {
        var catalog = await ReadCatalogAsync(cancellationToken);
        foreach (var entry in catalog.Entries)
        {
            if (!await VerifyEntryAsync(entry, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    public async ValueTask<bool> VerifyEntryAsync(
        ParquetArchiveEntry entry,
        CancellationToken cancellationToken)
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

    private async ValueTask<ParquetArchiveEntry> WritePartitionAsync<T>(
        string relativePath,
        T[] rows,
        string dataSet,
        int instrumentId,
        DateOnly tradingDay,
        string? resolution,
        string sourceAdapterVersion,
        CancellationToken cancellationToken)
    {
        var path = Resolve(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + ".tmp";
        await ParquetSerializer.SerializeAsync(
            rows,
            temporaryPath,
            Options,
            new Dictionary<string, string>
            {
                ["market_data.schema_version"] = ArchiveSchemaVersion
                    .ToString(CultureInfo.InvariantCulture),
                ["market_data.writer_version"] = _writerVersion
            },
            cancellationToken);
        File.Move(temporaryPath, path, true);
        var entry = new ParquetArchiveEntry(
            Normalize(relativePath),
            dataSet,
            instrumentId,
            tradingDay,
            resolution,
            rows.Length,
            new FileInfo(path).Length,
            await HashAsync(path, cancellationToken),
            ArchiveSchemaVersion,
            _writerVersion,
            sourceAdapterVersion);
        await UpsertCatalogAsync(entry, cancellationToken);
        return entry;
    }

    private async ValueTask UpsertCatalogAsync(
        ParquetArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ParquetArchiveCatalog catalog;
            var path = Path.Combine(_root, "archive-catalog.json");
            if (File.Exists(path))
            {
                await using var input = File.OpenRead(path);
                catalog = await JsonSerializer.DeserializeAsync<ParquetArchiveCatalog>(
                    input,
                    JsonOptions,
                    cancellationToken)
                    ?? new ParquetArchiveCatalog(1, DateTimeOffset.UtcNow, []);
            }
            else
            {
                Directory.CreateDirectory(_root);
                catalog = new ParquetArchiveCatalog(1, DateTimeOffset.UtcNow, []);
            }

            catalog.Entries.RemoveAll(existing =>
                string.Equals(
                    existing.RelativePath,
                    entry.RelativePath,
                    StringComparison.Ordinal));
            catalog.Entries.Add(entry);
            var updated = catalog with { UpdatedAt = DateTimeOffset.UtcNow };
            await using var output = File.Create(path + ".tmp");
            await JsonSerializer.SerializeAsync(
                output,
                updated,
                JsonOptions,
                cancellationToken);
            await output.FlushAsync(cancellationToken);
            output.Close();
            File.Move(path + ".tmp", path, true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private string Resolve(string relativePath)
    {
        var path = Path.GetFullPath(
            Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSeparator = _root.TrimEnd(Path.DirectorySeparatorChar) +
            Path.DirectorySeparatorChar;
        if (!path.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "归档路径越出配置的根目录。",
                nameof(relativePath));
        }

        return path;
    }

    private static string PartitionPath(
        string dataSet,
        DateOnly tradingDay,
        int instrumentId,
        string? resolution) =>
        resolution is null
            ? Path.Combine(
                dataSet,
                $"trading_day={tradingDay:yyyy-MM-dd}",
                $"instrument_id={instrumentId}",
                "data-v1.parquet")
            : Path.Combine(
                dataSet,
                $"trading_day={tradingDay:yyyy-MM-dd}",
                $"resolution={resolution}",
                $"instrument_id={instrumentId}",
                "data-v1.parquet");

    private static string Normalize(string path) =>
        path.Replace(Path.DirectorySeparatorChar, '/');

    private static async Task<string> HashAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash);
    }

    private static ParquetRawEventRow ToRow(RawMarketDataRecord record)
    {
        var marketEvent = record.Event;
        var row = new ParquetRawEventRow
        {
            InstrumentId = marketEvent.Header.Instrument.Value,
            Sequence = marketEvent.Header.Sequence,
            EventKind = marketEvent.Header.Kind.ToString(),
            ExchangeTimeUtc = marketEvent.Header.ExchangeTime.UtcDateTime,
            ReceiveTimeUtc = marketEvent.Header.ReceiveTime.UtcDateTime,
            Source = marketEvent.Header.Source,
            Quality = (int)marketEvent.Header.Quality,
            SchemaVersion = record.SchemaVersion,
            WriterVersion = record.WriterVersion,
            SourceAdapterVersion = record.SourceAdapterVersion
        };
        if (marketEvent.Trade is { } trade)
        {
            row.Price = trade.Price;
            row.Quantity = trade.Quantity;
            row.CumulativeVolume = trade.CumulativeVolume;
            row.CumulativeTurnover = trade.CumulativeTurnover;
            row.TradeDirection = trade.Direction.ToString();
        }
        else if (marketEvent.Quote is { } quote)
        {
            row.BidPrice = quote.BidPrice;
            row.BidSize = quote.BidSize;
            row.AskPrice = quote.AskPrice;
            row.AskSize = quote.AskSize;
        }
        else if (marketEvent.Depth is { } depth)
        {
            row.DepthSide = depth.Side.ToString();
            row.DepthLevel = depth.Level;
            row.DepthPrice = depth.Price;
            row.DepthSize = depth.Size;
            row.DepthOperation = depth.Operation.ToString();
        }
        else if (marketEvent.State is { } state)
        {
            row.OpenInterest = state.OpenInterest;
            row.PreviousSettlement = state.PreviousSettlement;
            row.UpperLimit = state.UpperLimit;
            row.LowerLimit = state.LowerLimit;
            row.TradingStatus = state.TradingStatus?.ToString();
        }

        return row;
    }

    private static RawMarketDataRecord FromRow(ParquetRawEventRow row)
    {
        var header = new MarketEventHeader(
            new InstrumentId(row.InstrumentId),
            new DateTimeOffset(DateTime.SpecifyKind(row.ExchangeTimeUtc, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(row.ReceiveTimeUtc, DateTimeKind.Utc)),
            row.Sequence,
            Enum.Parse<MarketEventKind>(row.EventKind),
            row.Source,
            (DataQuality)row.Quality);
        MarketDataEnvelope marketEvent = header.Kind switch
        {
            MarketEventKind.Trade => new MarketDataEnvelope(
                header,
                new TradeEvent(
                    row.Price ?? throw new InvalidDataException("缺少成交价格。"),
                    row.Quantity ?? 0,
                    row.CumulativeVolume,
                    row.CumulativeTurnover,
                    Enum.Parse<TradeDirection>(row.TradeDirection ?? "Unknown"))),
            MarketEventKind.Quote => new MarketDataEnvelope(
                header,
                new QuoteEvent(
                    row.BidPrice,
                    row.BidSize,
                    row.AskPrice,
                    row.AskSize)),
            MarketEventKind.Depth => new MarketDataEnvelope(
                header,
                new DepthEvent(
                    Enum.Parse<DepthSide>(
                        row.DepthSide ?? throw new InvalidDataException(
                            "缺少盘口方向。")),
                    row.DepthLevel ?? throw new InvalidDataException("缺少盘口档位。"),
                    row.DepthPrice ?? throw new InvalidDataException("缺少盘口价格。"),
                    row.DepthSize ?? throw new InvalidDataException("缺少盘口数量。"),
                    Enum.Parse<DepthOperation>(
                        row.DepthOperation ?? throw new InvalidDataException(
                            "缺少盘口操作类型。")))),
            MarketEventKind.InstrumentState => new MarketDataEnvelope(
                header,
                new InstrumentStateEvent(
                    row.OpenInterest,
                    row.PreviousSettlement,
                    row.UpperLimit,
                    row.LowerLimit,
                    row.TradingStatus is null
                        ? null
                        : Enum.Parse<TradingStatus>(row.TradingStatus))),
            _ => throw new InvalidDataException($"不支持的事件类型：{header.Kind}。")
        };
        return new RawMarketDataRecord(
            marketEvent,
            row.SchemaVersion,
            row.WriterVersion,
            row.SourceAdapterVersion);
    }

    private static ParquetBarRow ToRow(MarketBar bar) =>
        new()
        {
            InstrumentId = bar.Instrument.Value,
            Resolution = bar.Resolution.ToString(),
            TradingDay = bar.TradingDay.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            SessionId = bar.SessionId,
            StartTimeUtc = bar.Start.UtcDateTime,
            EndTimeUtc = bar.End.UtcDateTime,
            Open = bar.Open,
            High = bar.High,
            Low = bar.Low,
            Close = bar.Close,
            Volume = bar.Volume,
            QuoteVolume = bar.QuoteVolume,
            TradeCount = bar.TradeCount,
            OpenInterest = bar.OpenInterest,
            SettlementPrice = bar.SettlementPrice,
            IsComplete = bar.IsComplete,
            IsRegularSession = bar.IsRegularSession,
            HasGap = bar.HasGap,
            Revision = bar.Revision,
            Quality = (int)bar.Quality,
            SchemaVersion = bar.SchemaVersion
        };

    private static MarketBar FromRow(ParquetBarRow row) =>
        new(
            new InstrumentId(row.InstrumentId),
            Enum.Parse<BarResolution>(row.Resolution),
            DateOnly.ParseExact(
                row.TradingDay,
                "yyyyMMdd",
                CultureInfo.InvariantCulture),
            row.SessionId,
            new DateTimeOffset(
                DateTime.SpecifyKind(row.StartTimeUtc, DateTimeKind.Utc)),
            new DateTimeOffset(
                DateTime.SpecifyKind(row.EndTimeUtc, DateTimeKind.Utc)),
            row.Open,
            row.High,
            row.Low,
            row.Close,
            row.Volume,
            row.QuoteVolume,
            row.TradeCount,
            row.OpenInterest,
            row.SettlementPrice,
            row.IsComplete,
            row.IsRegularSession,
            row.HasGap,
            row.Revision,
            (DataQuality)row.Quality,
            row.SchemaVersion);

    private static int EventOrder(MarketEventKind kind) =>
        kind switch
        {
            MarketEventKind.Trade => 0,
            MarketEventKind.Quote => 1,
            MarketEventKind.Depth => 2,
            MarketEventKind.InstrumentState => 3,
            _ => 4
        };
}
