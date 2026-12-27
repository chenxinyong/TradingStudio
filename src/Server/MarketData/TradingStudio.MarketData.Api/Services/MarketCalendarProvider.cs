using System.Text.Json;
using Microsoft.Extensions.Options;

namespace TradingStudio.MarketData.Api;

/// <summary>
/// 读取并缓存 MarketDataApi:CalendarPath 下的年度交易日历文件。
/// 目录内容变化时自动重新加载；目录缺失或文件无效时抛出 <see cref="MarketDataApiException"/>。
/// </summary>
public sealed class MarketCalendarProvider
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile CachedCalendar? _calendar;

    public MarketCalendarProvider(IOptions<HistoricalApiOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Value.CalendarPath);
        _directory = Path.IsPathRooted(options.Value.CalendarPath)
            ? Path.GetFullPath(options.Value.CalendarPath)
            : Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                options.Value.CalendarPath));
    }

    public async ValueTask<MarketCalendarSnapshot> LoadAsync(
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_directory))
        {
            throw new MarketDataApiException(
                StatusCodes.Status503ServiceUnavailable,
                "calendar_unavailable",
                $"交易日历目录不存在：{_directory}。");
        }

        var files = Directory
            .EnumerateFiles(_directory, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        if (files.Length == 0)
        {
            throw new MarketDataApiException(
                StatusCodes.Status503ServiceUnavailable,
                "calendar_unavailable",
                $"交易日历目录没有 JSON 文件：{_directory}。");
        }

        var lastWriteUtc = files.Max(File.GetLastWriteTimeUtc);
        var cached = _calendar;
        if (cached is not null && cached.Matches(_directory, lastWriteUtc, files.Length))
        {
            return cached.Snapshot;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            cached = _calendar;
            if (cached is not null && cached.Matches(_directory, lastWriteUtc, files.Length))
            {
                return cached.Snapshot;
            }

            var tradingDays = new SortedSet<DateOnly>();
            var nightClosed = new SortedSet<DateOnly>();
            var sources = new List<string>();
            string? timezone = null;
            DateOnly? reviewedAt = null;
            foreach (var file in files)
            {
                CalendarDocument? document;
                try
                {
                    var json = await File.ReadAllTextAsync(file, cancellationToken);
                    document = JsonSerializer.Deserialize<CalendarDocument>(
                        json,
                        JsonOptions);
                }
                catch (JsonException exception)
                {
                    throw new MarketDataApiException(
                        StatusCodes.Status503ServiceUnavailable,
                        "calendar_unavailable",
                        $"交易日历文件无效：{Path.GetFileName(file)}：{exception.Message}");
                }

                if (document?.TradingDays is null || document.TradingDays.Length == 0)
                {
                    continue;
                }

                foreach (var day in document.TradingDays)
                {
                    tradingDays.Add(day);
                }

                if (document.NightSessionClosed is not null)
                {
                    foreach (var day in document.NightSessionClosed)
                    {
                        nightClosed.Add(day);
                    }
                }

                if (!string.IsNullOrWhiteSpace(document.Timezone))
                {
                    timezone ??= document.Timezone;
                }

                if (document.Sources is not null)
                {
                    sources.AddRange(document.Sources.Where(
                        source => !string.IsNullOrWhiteSpace(source)));
                }

                if (document.ReviewedAt.HasValue &&
                    (!reviewedAt.HasValue || document.ReviewedAt > reviewedAt))
                {
                    reviewedAt = document.ReviewedAt;
                }
            }

            if (tradingDays.Count == 0)
            {
                throw new MarketDataApiException(
                    StatusCodes.Status503ServiceUnavailable,
                    "calendar_unavailable",
                    $"交易日历目录没有有效交易日：{_directory}。");
            }

            var snapshot = new MarketCalendarSnapshot(
                timezone ?? "Asia/Shanghai",
                tradingDays.ToArray(),
                nightClosed.ToArray(),
                sources.Distinct(StringComparer.Ordinal).ToArray(),
                reviewedAt);
            _calendar = new CachedCalendar(_directory, lastWriteUtc, files.Length, snapshot);
            return snapshot;
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record CachedCalendar(
        string Directory,
        DateTime LastWriteUtc,
        int FileCount,
        MarketCalendarSnapshot Snapshot)
    {
        public bool Matches(string directory, DateTime lastWriteUtc, int fileCount) =>
            string.Equals(Directory, directory, StringComparison.Ordinal) &&
            LastWriteUtc == lastWriteUtc &&
            FileCount == fileCount;
    }

    private sealed record CalendarDocument(
        int SchemaVersion,
        int Year,
        string? Timezone,
        DateOnly[]? TradingDays,
        DateOnly[]? NightSessionClosed,
        string[]? Sources,
        DateOnly? ReviewedAt);
}

/// <summary>合并后的交易日历快照。</summary>
public sealed record MarketCalendarSnapshot(
    string Timezone,
    DateOnly[] TradingDays,
    DateOnly[] NightSessionClosed,
    string[] Sources,
    DateOnly? ReviewedAt);
