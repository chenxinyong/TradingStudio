using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Aggregation;

public sealed class DerivedBarAggregator
{
    private static readonly BarResolution[] IntradayResolutions =
    [
        BarResolution.ThreeMinutes,
        BarResolution.FiveMinutes,
        BarResolution.FifteenMinutes,
        BarResolution.ThirtyMinutes,
        BarResolution.Hour
    ];

    private readonly InstrumentCatalog? _catalog;
    private readonly ITradingCalendar? _tradingCalendar;
    private readonly Dictionary<InstrumentId, SessionCalendar> _calendars = [];

    public DerivedBarAggregator(
        InstrumentCatalog? catalog = null,
        ITradingCalendar? tradingCalendar = null)
    {
        _catalog = catalog;
        _tradingCalendar = tradingCalendar;
    }

    public IReadOnlyList<MarketBar> Aggregate(
        IReadOnlyCollection<MarketBar> minuteBars)
    {
        ArgumentNullException.ThrowIfNull(minuteBars);
        var ordered = minuteBars
            .Where(bar => bar.Resolution == BarResolution.Minute)
            .OrderBy(bar => bar.Start)
            .ToArray();
        if (ordered.Any(bar => !bar.IsComplete))
        {
            throw new InvalidOperationException(
                "只能从已完成的分钟 K 线生成派生 K 线。");
        }

        var result = new List<MarketBar>();
        foreach (var sessionGroup in ordered.GroupBy(bar => (
            bar.Instrument,
            bar.TradingDay,
            bar.SessionId)))
        {
            var group = sessionGroup.ToArray();
            var sessionStart = group[0].Start;
            DateTimeOffset? sessionEnd = null;
            if (TryGetCalendar(group[0].Instrument, out var calendar) &&
                calendar.TryResolve(group[0].Start, out var match))
            {
                sessionStart = match.SessionStart;
                sessionEnd = match.SessionEnd;
            }

            foreach (var resolution in IntradayResolutions)
            {
                result.AddRange(AggregateIntraday(
                    group,
                    resolution,
                    sessionStart,
                    sessionEnd));
            }
        }

        foreach (var dayGroup in ordered.GroupBy(bar => (
            bar.Instrument,
            bar.TradingDay)))
        {
            result.Add(CombineDay(dayGroup.ToArray()));
        }

        return result;
    }

    private MarketBar CombineDay(MarketBar[] bars)
    {
        var first = bars[0];
        var last = bars[^1];
        var start = first.Start;
        var end = last.End;
        var complete = bars.All(bar => bar.IsComplete);
        if (_catalog is not null &&
            _catalog.TryGet(first.Instrument, out var definition))
        {
            var calendar = GetCalendar(first.Instrument, definition);
            if (calendar.TryGetTradingDayRange(
                first.TradingDay,
                out var dayStart,
                out var dayEnd))
            {
                start = dayStart;
                end = dayEnd;
                complete = IsCompleteTradingDay(
                    bars,
                    definition.TradingSessions,
                    calendar);
            }
        }

        var day = Combine(
            bars,
            BarResolution.Day,
            complete,
            start,
            end);
        return complete
            ? day
            : day with
            {
                HasGap = true,
                Quality = day.Quality == DataQuality.Corrected
                    ? DataQuality.Corrected
                    : DataQuality.Partial
            };
    }

    private static bool IsCompleteTradingDay(
        MarketBar[] bars,
        IReadOnlyCollection<TradingSession> sessions,
        SessionCalendar calendar)
    {
        var bySession = bars
            .GroupBy(bar => bar.SessionId ?? string.Empty)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(bar => bar.Start).ToArray(),
                StringComparer.Ordinal);
        foreach (var session in sessions)
        {
            if (!bySession.TryGetValue(session.Id, out var sessionBars) ||
                !calendar.TryResolve(sessionBars[0].Start, out var match) ||
                !string.Equals(
                    match.Session.Id,
                    session.Id,
                    StringComparison.Ordinal) ||
                sessionBars[0].Start != match.SessionStart ||
                sessionBars[^1].End != match.SessionEnd ||
                !sessionBars.All(bar => bar.IsComplete))
            {
                return false;
            }
        }

        return true;
    }

    private static IEnumerable<MarketBar> AggregateIntraday(
        IReadOnlyList<MarketBar> bars,
        BarResolution resolution,
        DateTimeOffset sessionStart,
        DateTimeOffset? sessionEnd)
    {
        var spanMinutes = ResolutionMinutes(resolution);
        var buckets = new SortedDictionary<DateTimeOffset, List<MarketBar>>();
        foreach (var bar in bars)
        {
            var bucketStart = GetBucketStart(
                bar.Start,
                sessionStart,
                spanMinutes);
            if (!buckets.TryGetValue(bucketStart, out var bucketBars))
            {
                bucketBars = [];
                buckets[bucketStart] = bucketBars;
            }

            bucketBars.Add(bar);
        }

        var result = new List<MarketBar>(buckets.Count);
        foreach (var pair in buckets)
        {
            var ordered = pair.Value
                .OrderBy(bar => bar.Start)
                .ToArray();
            var complete = ordered.Length == spanMinutes &&
                ordered[0].Start == pair.Key &&
                IsContiguous(ordered);
            var bucketEnd = pair.Key.AddMinutes(spanMinutes);
            if (sessionEnd.HasValue && bucketEnd > sessionEnd.Value)
            {
                bucketEnd = sessionEnd.Value;
            }

            result.Add(Combine(
                ordered,
                resolution,
                complete,
                pair.Key,
                bucketEnd));
        }

        return result;
    }

    private static bool IsContiguous(IReadOnlyList<MarketBar> bars)
    {
        for (var index = 1; index < bars.Count; index++)
        {
            if (bars[index - 1].End != bars[index].Start)
            {
                return false;
            }
        }

        return true;
    }

    private static DateTimeOffset GetBucketStart(
        DateTimeOffset barStart,
        DateTimeOffset sessionStart,
        int spanMinutes)
    {
        var offsetMinutes = (barStart - sessionStart).TotalMinutes;
        var bucketIndex = (long)Math.Floor(offsetMinutes / spanMinutes);
        return sessionStart.AddMinutes(bucketIndex * spanMinutes);
    }

    private static MarketBar Combine(
        IEnumerable<MarketBar> bars,
        BarResolution resolution,
        bool expectedLength = true,
        DateTimeOffset? startOverride = null,
        DateTimeOffset? endOverride = null)
    {
        var values = bars.ToArray();
        if (values.Length == 0)
        {
            throw new InvalidOperationException("无法聚合空的 K 线分组。");
        }

        var first = values[0];
        var last = values[^1];
        return new MarketBar(
            first.Instrument,
            resolution,
            first.TradingDay,
            resolution == BarResolution.Day ? null : first.SessionId,
            startOverride ?? first.Start,
            endOverride ?? last.End,
            first.Open,
            values.Max(bar => bar.High),
            values.Min(bar => bar.Low),
            last.Close,
            values.Sum(bar => bar.Volume),
            values.Sum(bar => bar.QuoteVolume),
            values.Sum(bar => bar.TradeCount),
            last.OpenInterest,
            last.SettlementPrice,
            expectedLength && values.All(bar => bar.IsComplete),
            values.All(bar => bar.IsRegularSession),
            values.Any(bar => bar.HasGap),
            values.Max(bar => bar.Revision),
            values.Any(bar => bar.Quality.HasFlag(DataQuality.Corrected))
                ? DataQuality.Corrected
                : !expectedLength ||
                  values.Any(bar => bar.Quality.HasFlag(DataQuality.Partial))
                    ? DataQuality.Partial
                    : DataQuality.Complete,
            Math.Max(
                SchemaVersion.Current,
                values.Max(bar => bar.SchemaVersion)));
    }

    private static int ResolutionMinutes(BarResolution resolution) =>
        resolution switch
        {
            BarResolution.ThreeMinutes => 3,
            BarResolution.FiveMinutes => 5,
            BarResolution.FifteenMinutes => 15,
            BarResolution.ThirtyMinutes => 30,
            BarResolution.Hour => 60,
            _ => throw new ArgumentOutOfRangeException(nameof(resolution))
        };

    private bool TryGetCalendar(
        InstrumentId instrument,
        out SessionCalendar calendar)
    {
        calendar = null!;
        if (_catalog is null ||
            !_catalog.TryGet(instrument, out var definition))
        {
            return false;
        }

        calendar = GetCalendar(instrument, definition);
        return true;
    }

    private SessionCalendar GetCalendar(
        InstrumentId instrument,
        InstrumentDefinition definition)
    {
        if (!_calendars.TryGetValue(instrument, out var calendar))
        {
            calendar = new SessionCalendar(
                definition.TradingSessions,
                ChinaFuturesSessions.TimeZone,
                _tradingCalendar);
            _calendars[instrument] = calendar;
        }

        return calendar;
    }
}
