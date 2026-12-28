using System.Diagnostics;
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
    private double _rawReadSeconds;
    private double _rawWriteSeconds;
    private double _barsReadSeconds;
    private double _barsWriteSeconds;
    private double _verifySeconds;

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

    public double LastRawReadSeconds => _rawReadSeconds;

    public double LastRawWriteSeconds => _rawWriteSeconds;

    public double LastBarsReadSeconds => _barsReadSeconds;

    public double LastBarsWriteSeconds => _barsWriteSeconds;

    public double LastVerifySeconds => _verifySeconds;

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
        _rawReadSeconds = 0;
        _rawWriteSeconds = 0;
        _barsReadSeconds = 0;
        _barsWriteSeconds = 0;
        _verifySeconds = 0;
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
            var started = Stopwatch.GetTimestamp();
            await foreach (var record in _rawStore.ReplayAsync(
                item.Definition.Id,
                start,
                end,
                cancellationToken))
            {
                raw.Add(record);
            }

            _rawReadSeconds += Stopwatch.GetElapsedTime(started).TotalSeconds;

            if (raw.Count > 0)
            {
                started = Stopwatch.GetTimestamp();
                entries.Add(await _archive.WriteRawAsync(
                    tradingDay,
                    raw,
                    cancellationToken));
                _rawWriteSeconds += Stopwatch.GetElapsedTime(started).TotalSeconds;
                partitions++;
            }

            var bars = new List<MarketBar>();
            started = Stopwatch.GetTimestamp();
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

            _barsReadSeconds += Stopwatch.GetElapsedTime(started).TotalSeconds;

            started = Stopwatch.GetTimestamp();
            var barEntries = await _archive.WriteBarsAsync(
                bars,
                cancellationToken);
            _barsWriteSeconds += Stopwatch.GetElapsedTime(started).TotalSeconds;
            entries.AddRange(barEntries);
            partitions += barEntries.Count;
        }

        var verifyStarted = Stopwatch.GetTimestamp();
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

        _verifySeconds = Stopwatch.GetElapsedTime(verifyStarted).TotalSeconds;

        return partitions;
    }
}
