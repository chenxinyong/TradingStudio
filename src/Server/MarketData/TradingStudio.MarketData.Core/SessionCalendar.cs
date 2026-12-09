using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Core;

public sealed class SessionCalendar
{
    private static readonly TimeOnly NightSessionStart =
        new(18, 0);

    private readonly IReadOnlyCollection<TradingSession> _sessions;
    private readonly TimeZoneInfo _timeZone;
    private readonly ITradingCalendar? _tradingCalendar;

    public SessionCalendar(
        IEnumerable<TradingSession> sessions,
        TimeZoneInfo timeZone,
        ITradingCalendar? tradingCalendar = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        _timeZone = timeZone ?? throw new ArgumentNullException(nameof(timeZone));
        _tradingCalendar = tradingCalendar;
        _sessions = sessions.ToArray();
        if (_sessions.Count == 0)
        {
            throw new ArgumentException("至少需要一个交易时段。", nameof(sessions));
        }
    }

    public bool TryGetTradingDayRange(
        DateOnly tradingDay,
        out DateTimeOffset start,
        out DateTimeOffset end)
    {
        start = default;
        end = default;
        if (_tradingCalendar is not null)
        {
            return TryGetTradingDayRangeWithCalendar(
                tradingDay,
                ref start,
                ref end);
        }

        var found = false;
        for (var offset = -4; offset <= 0; offset++)
        {
            var date = tradingDay.AddDays(offset);
            foreach (var session in _sessions)
            {
                var candidate = CreateOffset(date, session.StartTime);
                if (!TryResolve(candidate, out var match) ||
                    match.TradingDay != tradingDay)
                {
                    continue;
                }

                if (!found || candidate < start)
                {
                    start = candidate;
                }

                if (!found || match.SessionEnd > end)
                {
                    end = match.SessionEnd;
                }

                found = true;
            }
        }

        return found;
    }

    public bool TryResolve(DateTimeOffset marketTime, out TradingSessionMatch match)
    {
        var localTime = TimeZoneInfo.ConvertTime(marketTime, _timeZone);
        var localDate = DateOnly.FromDateTime(localTime.DateTime);

        foreach (var session in _sessions)
        {
            for (var offset = -1; offset <= 0; offset++)
            {
                var startDate = localDate.AddDays(offset);
                if (!IsSessionDateAllowed(session, startDate))
                {
                    continue;
                }

                var start = CreateOffset(startDate, session.StartTime);
                var end = session.CrossesMidnight
                    ? CreateOffset(startDate.AddDays(1), session.EndTime)
                    : CreateOffset(startDate, session.EndTime);

                if (localTime < start || localTime >= end)
                {
                    continue;
                }

                var tradingDay = GetTradingDay(
                    startDate,
                    start,
                    end,
                    session,
                    _tradingCalendar);
                match = new TradingSessionMatch(
                    session,
                    start,
                    end,
                    localTime,
                    tradingDay);
                return true;
            }
        }

        match = default;
        return false;
    }

    private bool TryGetTradingDayRangeWithCalendar(
        DateOnly tradingDay,
        ref DateTimeOffset start,
        ref DateTimeOffset end)
    {
        if (!_tradingCalendar!.IsTradingDay(tradingDay))
        {
            return false;
        }

        var found = false;
        foreach (var session in _sessions)
        {
            if (IsNightSession(session))
            {
                DateOnly previousTradingDay;
                try
                {
                    previousTradingDay =
                        _tradingCalendar!.PreviousTradingDay(tradingDay);
                }
                catch (InvalidOperationException)
                {
                    continue;
                }

                if (_tradingCalendar!.IsNightSessionClosed(
                    previousTradingDay))
                {
                    continue;
                }

                var sessionStart = CreateOffset(
                    previousTradingDay,
                    session.StartTime);
                var sessionEnd = session.CrossesMidnight
                    ? CreateOffset(
                        previousTradingDay.AddDays(1),
                        session.EndTime)
                    : CreateOffset(previousTradingDay, session.EndTime);
                if (!found || sessionStart < start)
                {
                    start = sessionStart;
                }

                if (!found || sessionEnd > end)
                {
                    end = sessionEnd;
                }

                found = true;
                continue;
            }

            if (!_tradingCalendar!.IsTradingDay(tradingDay))
            {
                continue;
            }

            var dayStart = CreateOffset(tradingDay, session.StartTime);
            var dayEnd = CreateOffset(tradingDay, session.EndTime);
            if (!found || dayStart < start)
            {
                start = dayStart;
            }

            if (!found || dayEnd > end)
            {
                end = dayEnd;
            }

            found = true;
        }

        return found;
    }

    private bool IsSessionDateAllowed(
        TradingSession session,
        DateOnly startDate)
    {
        if (_tradingCalendar is null)
        {
            return startDate.DayOfWeek is not (
                DayOfWeek.Saturday or DayOfWeek.Sunday);
        }

        if (!_tradingCalendar.IsTradingDay(startDate))
        {
            return false;
        }

        return !IsNightSession(session) ||
            !_tradingCalendar.IsNightSessionClosed(startDate);
    }

    private static bool IsNightSession(TradingSession session) =>
        session.StartTime >= NightSessionStart;

    private static DateOnly GetTradingDay(
        DateOnly startDate,
        DateTimeOffset start,
        DateTimeOffset end,
        TradingSession session,
        ITradingCalendar? tradingCalendar)
    {
        if (!session.CrossesMidnight && start.TimeOfDay < TimeSpan.FromHours(18))
        {
            return startDate;
        }

        if (tradingCalendar is not null)
        {
            return tradingCalendar.NextTradingDay(startDate);
        }

        var candidate = session.CrossesMidnight
            ? DateOnly.FromDateTime(end.DateTime)
            : startDate.AddDays(1);
        return NextBusinessDay(candidate);
    }

    private DateTimeOffset CreateOffset(DateOnly date, TimeOnly time)
    {
        var dateTime = date.ToDateTime(time, DateTimeKind.Unspecified);
        var offset = _timeZone.GetUtcOffset(dateTime);
        return new DateTimeOffset(dateTime, offset);
    }

    private static DateOnly NextBusinessDay(DateOnly date)
    {
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            date = date.AddDays(1);
        }

        return date;
    }
}
