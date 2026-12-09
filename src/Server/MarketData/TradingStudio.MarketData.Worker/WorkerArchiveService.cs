using System.Globalization;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Archive.Parquet;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Worker;

public sealed class WorkerArchiveService
{
    private static readonly BarResolution[] Resolutions =
    [
        BarResolution.Minute,
        BarResolution.ThreeMinutes,
        BarResolution.FiveMinutes,
        BarResolution.FifteenMinutes,
        BarResolution.ThirtyMinutes,
        BarResolution.Hour,
        BarResolution.Day
    ];

    private readonly IRawMarketDataStore _rawStore;
    private readonly IMinuteBarStore _minuteStore;
    private readonly IDerivedBarStore _derivedStore;
    private readonly ParquetArchive _archive;
    private readonly string? _statePath;
    private readonly ITradingCalendar? _tradingCalendar;

    public WorkerArchiveService(
        IRawMarketDataStore rawStore,
        IMinuteBarStore minuteStore,
        IDerivedBarStore derivedStore,
        ParquetArchive archive,
        string? statePath = null,
        ITradingCalendar? tradingCalendar = null)
    {
        _rawStore = rawStore ?? throw new ArgumentNullException(nameof(rawStore));
        _minuteStore = minuteStore ?? throw new ArgumentNullException(nameof(minuteStore));
        _derivedStore = derivedStore ?? throw new ArgumentNullException(nameof(derivedStore));
        _archive = archive ?? throw new ArgumentNullException(nameof(archive));
        _statePath = statePath;
        _tradingCalendar = tradingCalendar;
    }

    public async ValueTask<DateOnly?> ReadArchivedThroughAsync(
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_statePath) ||
            !File.Exists(_statePath))
        {
            return null;
        }

        var text = await File.ReadAllTextAsync(
            _statePath,
            cancellationToken);
        return DateOnly.TryParseExact(
            text.Trim(),
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var day)
            ? day
            : null;
    }

    public async ValueTask WriteArchivedThroughAsync(
        DateOnly tradingDay,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_statePath))
        {
            return;
        }

        var directory = Path.GetDirectoryName(_statePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = _statePath + ".tmp";
        await File.WriteAllTextAsync(
            temporaryPath,
            tradingDay.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            cancellationToken);
        File.Move(temporaryPath, _statePath, overwrite: true);
    }

    public async ValueTask<int> ArchiveDayAsync(
        IReadOnlyCollection<SubscriptionPlanItem> plan,
        DateOnly tradingDay,
        CancellationToken cancellationToken)
    {
        var partitions = 0;
        var entries = new List<ParquetArchiveEntry>();
        foreach (var item in plan)
        {
            var calendar = new SessionCalendar(
                item.Definition.TradingSessions,
                ChinaFuturesSessions.TimeZone,
                _tradingCalendar);
            if (!calendar.TryGetTradingDayRange(
                tradingDay,
                out var start,
                out var end))
            {
                continue;
            }

            var raw = new List<RawMarketDataRecord>();
            await foreach (var record in _rawStore.ReplayAsync(
                item.Definition.Id,
                start,
                end,
                cancellationToken))
            {
                raw.Add(record);
            }

            if (raw.Count > 0)
            {
                entries.Add(await _archive.WriteRawAsync(
                    tradingDay,
                    raw,
                    cancellationToken));
                partitions++;
            }

            var bars = new List<MarketBar>();
            await foreach (var bar in _minuteStore.ReadMinuteBarsAsync(
                item.Definition.Id,
                start,
                end,
                cancellationToken))
            {
                bars.Add(bar);
            }

            foreach (var resolution in Resolutions.Where(
                resolution => resolution != BarResolution.Minute))
            {
                await foreach (var bar in _derivedStore.ReadDerivedBarsAsync(
                    item.Definition.Id,
                    resolution,
                    start,
                    end,
                    cancellationToken))
                {
                    bars.Add(bar);
                }
            }

            var barEntries = await _archive.WriteBarsAsync(
                bars,
                cancellationToken);
            entries.AddRange(barEntries);
            partitions += barEntries.Count;
        }

        foreach (var entry in entries)
        {
            if (!await _archive.VerifyEntryAsync(
                entry,
                cancellationToken))
            {
                throw new InvalidDataException(
                    $"归档校验失败：{entry.RelativePath}（交易日 {tradingDay:yyyy-MM-dd}）。");
            }
        }

        return partitions;
    }
}
