namespace TradingStudio.MarketData.Core;

/// <summary>
/// 交易所交易日历。夜盘归属、节假日和节前夜盘关闭都从这里解析，
/// 不使用“跳过周末”代替完整交易日历。
/// </summary>
public interface ITradingCalendar
{
    bool IsTradingDay(DateOnly date);

    DateOnly NextTradingDay(DateOnly date);

    DateOnly PreviousTradingDay(DateOnly date);

    bool IsNightSessionClosed(DateOnly date);
}

/// <summary>
/// 显式交易日集合。必须覆盖被查询的日期范围。
/// </summary>
public sealed class TradingCalendar : ITradingCalendar
{
    private readonly HashSet<DateOnly> _tradingDays;
    private readonly HashSet<DateOnly> _nightSessionClosed;
    private readonly DateOnly _firstDay;
    private readonly DateOnly _lastDay;

    public TradingCalendar(
        IEnumerable<DateOnly> tradingDays,
        IEnumerable<DateOnly>? nightSessionClosed = null)
    {
        ArgumentNullException.ThrowIfNull(tradingDays);
        _tradingDays = tradingDays
            .Distinct()
            .OrderBy(date => date)
            .ToHashSet();
        if (_tradingDays.Count == 0)
        {
            throw new ArgumentException(
                "交易日历至少需要一个交易日。",
                nameof(tradingDays));
        }

        _firstDay = _tradingDays.Min();
        _lastDay = _tradingDays.Max();
        _nightSessionClosed = nightSessionClosed?
            .Distinct()
            .ToHashSet() ?? [];
    }

    public bool IsTradingDay(DateOnly date) =>
        _tradingDays.Contains(date);

    public DateOnly NextTradingDay(DateOnly date)
    {
        for (var candidate = date.AddDays(1);
             candidate <= _lastDay;
             candidate = candidate.AddDays(1))
        {
            if (_tradingDays.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"交易日历未覆盖 {date:yyyy-MM-dd} 之后的日期；" +
            $"最后交易日为 {_lastDay:yyyy-MM-dd}。");
    }

    public DateOnly PreviousTradingDay(DateOnly date)
    {
        for (var candidate = date.AddDays(-1);
             candidate >= _firstDay;
             candidate = candidate.AddDays(-1))
        {
            if (_tradingDays.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"交易日历未覆盖 {date:yyyy-MM-dd} 之前的日期；" +
            $"最早交易日为 {_firstDay:yyyy-MM-dd}。");
    }

    public bool IsNightSessionClosed(DateOnly date) =>
        _nightSessionClosed.Contains(date);

    public IReadOnlyCollection<DateOnly> TradingDays => _tradingDays;

    public IReadOnlyCollection<DateOnly> NightSessionClosedDates =>
        _nightSessionClosed;
}
