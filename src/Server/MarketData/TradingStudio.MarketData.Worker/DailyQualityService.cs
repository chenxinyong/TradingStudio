using System.Text.Json;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;
using Microsoft.Extensions.Logging;

namespace TradingStudio.MarketData.Worker;

public sealed record InstrumentQualityReport(
    string Exchange,
    string Instrument,
    int ExpectedMinutes,
    int BarCount,
    int MissingMinutes,
    int GapBars,
    int PartialBars,
    string Status);

public sealed record DailyQualityReport(
    DateOnly TradingDay,
    DateTimeOffset GeneratedAt,
    int Instruments,
    int ExpectedMinutes,
    int BarCount,
    int MissingMinutes,
    int GapBars,
    int PartialBars,
    double Coverage,
    IReadOnlyList<InstrumentQualityReport> Details);

/// <summary>
/// 收盘后按交易日生成数据质量报告：分钟覆盖率、缺口、部分质量。
/// 期望分钟数来自 ChinaFuturesSessions，不是固定 24 小时。
/// </summary>
public sealed class DailyQualityService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly IMinuteBarStore _minuteStore;
    private readonly ILogger _logger;
    private readonly string _outputDirectory;
    private readonly ITradingCalendar? _tradingCalendar;

    public DailyQualityService(
        IMinuteBarStore minuteStore,
        ILogger logger,
        string outputDirectory,
        ITradingCalendar? tradingCalendar = null)
    {
        _minuteStore = minuteStore ??
            throw new ArgumentNullException(nameof(minuteStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _outputDirectory = outputDirectory ??
            throw new ArgumentNullException(nameof(outputDirectory));
        _tradingCalendar = tradingCalendar;
    }

    public async ValueTask<DailyQualityReport> BuildAsync(
        DateOnly tradingDay,
        IReadOnlyCollection<SubscriptionPlanItem> plan,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var details = new List<InstrumentQualityReport>(plan.Count);
        var seen = new HashSet<InstrumentId>();
        foreach (var item in plan)
        {
            if (!seen.Add(item.Definition.Id))
            {
                continue;
            }

            var calendar = new SessionCalendar(
                item.Definition.TradingSessions,
                ChinaFuturesSessions.TimeZone,
                _tradingCalendar);
            var expectedMinutes = 0;
            var barCount = 0;
            var gapBars = 0;
            var partialBars = 0;
            if (calendar.TryGetTradingDayRange(
                tradingDay,
                out var start,
                out var end))
            {
                expectedMinutes = CountExpectedMinutes(
                    calendar,
                    start,
                    end);
                await foreach (var bar in _minuteStore.ReadMinuteBarsAsync(
                    item.Definition.Id,
                    start,
                    end,
                    cancellationToken))
                {
                    barCount++;
                    if (bar.HasGap)
                    {
                        gapBars++;
                    }

                    if (bar.Quality != DataQuality.Complete)
                    {
                        partialBars++;
                    }
                }
            }

            var missingMinutes = Math.Max(
                0,
                expectedMinutes - barCount);
            var status = barCount == 0
                ? "Missing"
                : missingMinutes == 0 &&
                  gapBars == 0 &&
                  partialBars == 0
                    ? "Complete"
                    : "Partial";
            details.Add(new InstrumentQualityReport(
                item.Contract.ExchangeId,
                item.Contract.InstrumentId,
                expectedMinutes,
                barCount,
                missingMinutes,
                gapBars,
                partialBars,
                status));
        }

        var totalExpected = details.Sum(detail => detail.ExpectedMinutes);
        var totalBars = details.Sum(detail => detail.BarCount);
        var report = new DailyQualityReport(
            tradingDay,
            DateTimeOffset.UtcNow,
            details.Count,
            totalExpected,
            totalBars,
            details.Sum(detail => detail.MissingMinutes),
            details.Sum(detail => detail.GapBars),
            details.Sum(detail => detail.PartialBars),
            totalExpected == 0
                ? 0
                : totalBars / (double)totalExpected,
            details);
        Directory.CreateDirectory(_outputDirectory);
        var path = Path.Combine(
            _outputDirectory,
            tradingDay.ToString("yyyyMMdd") + ".json");
        var temporaryPath = path + ".tmp";
        await File.WriteAllTextAsync(
            temporaryPath,
            JsonSerializer.Serialize(report, JsonOptions),
            cancellationToken);
        File.Move(temporaryPath, path, overwrite: true);
        _logger.LogInformation(
            "数据质量报告完成：交易日 {TradingDay}，合约 {Instruments} 个，" +
            "分钟覆盖率 {Coverage:P2}，缺失 {Missing}，缺口 {Gaps}，" +
            "部分质量 {Partial}，文件 {Path}。",
            tradingDay,
            report.Instruments,
            report.Coverage,
            report.MissingMinutes,
            report.GapBars,
            report.PartialBars,
            path);
        return report;
    }

    private static int CountExpectedMinutes(
        SessionCalendar calendar,
        DateTimeOffset start,
        DateTimeOffset end)
    {
        var count = 0;
        for (var minute = start;
             minute < end;
             minute = minute.AddMinutes(1))
        {
            if (calendar.TryResolve(minute, out _))
            {
                count++;
            }
        }

        return count;
    }
}
