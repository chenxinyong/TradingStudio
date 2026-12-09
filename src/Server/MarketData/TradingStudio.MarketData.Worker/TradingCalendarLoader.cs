using System.Text.Json;
using TradingStudio.MarketData.Core;
using Microsoft.Extensions.Logging;

namespace TradingStudio.MarketData.Worker;

/// <summary>
/// 从 data/calendars/*.json 加载显式交易日历。目录不存在时返回 null，
/// 由调用方决定是否回退到仅跳周末的兼容模式。
/// </summary>
public static class TradingCalendarLoader
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public static TradingCalendar? Load(
        string directory,
        ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(logger);
        if (!Directory.Exists(directory))
        {
            logger.LogWarning(
                "交易日历目录不存在：{Directory}；将使用仅跳周末的兼容模式。",
                directory);
            return null;
        }

        var tradingDays = new List<DateOnly>();
        var nightClosed = new List<DateOnly>();
        foreach (var file in Directory
            .EnumerateFiles(directory, "*.json")
            .OrderBy(path => path, StringComparer.Ordinal))
        {
            var document = JsonSerializer.Deserialize<CalendarDocument>(
                File.ReadAllText(file),
                JsonOptions);
            if (document?.TradingDays is null ||
                document.TradingDays.Length == 0)
            {
                logger.LogWarning(
                    "交易日历文件没有交易日：{File}。",
                    file);
                continue;
            }

            tradingDays.AddRange(document.TradingDays);
            if (document.NightSessionClosed is { Length: > 0 })
            {
                nightClosed.AddRange(document.NightSessionClosed);
            }

            logger.LogInformation(
                "已加载交易日历：{File}，交易日 {TradingDays} 个，" +
                "夜盘关闭日 {NightClosed} 个。",
                file,
                document.TradingDays.Length,
                document.NightSessionClosed?.Length ?? 0);
        }

        if (tradingDays.Count == 0)
        {
            logger.LogWarning(
                "交易日历目录没有有效文件：{Directory}；使用仅跳周末的兼容模式。",
                directory);
            return null;
        }

        return new TradingCalendar(tradingDays, nightClosed);
    }

    private sealed record CalendarDocument(
        int Year,
        DateOnly[] TradingDays,
        DateOnly[]? NightSessionClosed,
        string[]? Sources,
        DateOnly? ReviewedAt);
}
