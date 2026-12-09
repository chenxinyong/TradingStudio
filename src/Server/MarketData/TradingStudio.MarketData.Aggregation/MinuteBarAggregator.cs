using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Aggregation;

public sealed class MinuteBarAggregator : IBarAggregator
{
    private readonly InstrumentCatalog _catalog;
    private readonly ITradingCalendar? _tradingCalendar;
    private readonly Dictionary<InstrumentId, InstrumentState> _instruments = [];

    public MinuteBarAggregator(
        InstrumentCatalog catalog,
        ITradingCalendar? tradingCalendar = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _tradingCalendar = tradingCalendar;
    }

    public bool TryProcess(
        in MarketDataEnvelope marketEvent,
        out BarTransition transition)
    {
        if (!_catalog.TryGet(
            marketEvent.Header.Instrument,
            out var definition))
        {
            throw new InvalidOperationException(
                $"合约 {marketEvent.Header.Instrument.Value} 不在合约目录中。");
        }

        if (!_instruments.TryGetValue(definition.Id, out var instrument))
        {
            instrument = new InstrumentState(
                definition,
                _tradingCalendar);
            _instruments[definition.Id] = instrument;
        }

        return marketEvent.Header.Kind switch
        {
            MarketEventKind.Trade => instrument.TryProcessTrade(
                marketEvent,
                out transition),
            MarketEventKind.InstrumentState => instrument.TryProcessState(
                marketEvent,
                out transition),
            _ => CompleteWithoutTransition(out transition)
        };
    }

    public IReadOnlyList<MarketBar> Flush()
    {
        var completed = new List<MarketBar>();
        foreach (var instrument in _instruments.Values)
        {
            if (instrument.Flush() is { } bar)
            {
                completed.Add(bar);
            }
        }

        return completed;
    }

    public void ResetCumulativeBaseline(InstrumentId instrument)
    {
        if (_instruments.TryGetValue(instrument, out var state))
        {
            state.ResetCumulativeBaseline();
        }
    }

    public void SeedFromRaw(
        in MarketDataEnvelope marketEvent)
    {
        TryProcess(marketEvent, out _);
    }

    public void SeedCumulativeBaseline(
        in MarketDataEnvelope marketEvent)
    {
        if (!_instruments.TryGetValue(
            marketEvent.Header.Instrument,
            out var instrument))
        {
            if (!_catalog.TryGet(
                marketEvent.Header.Instrument,
                out var definition))
            {
                throw new InvalidOperationException(
                    $"合约 {marketEvent.Header.Instrument.Value} " +
                    "不在合约目录中。");
            }

            instrument = new InstrumentState(
                definition,
                _tradingCalendar);
            _instruments[definition.Id] = instrument;
        }

        instrument.SeedCumulativeBaseline(marketEvent);
    }

    public void RestoreRevision(
        InstrumentId instrument,
        DateTimeOffset start,
        int revision)
    {
        if (_instruments.TryGetValue(instrument, out var state))
        {
            state.RestoreRevision(start, revision);
        }
    }

    private static bool CompleteWithoutTransition(out BarTransition transition)
    {
        transition = default;
        return false;
    }

    private sealed class InstrumentState
    {
        private static readonly TimeSpan CompletedRetention =
            TimeSpan.FromDays(2);

        private readonly InstrumentDefinition _definition;
        private readonly SessionCalendar _calendar;
        private readonly Dictionary<DateTimeOffset, WorkingBar> _completed = [];
        private long? _lastCumulativeVolume;
        private decimal? _lastCumulativeTurnover;
        private decimal? _openInterest;
        private decimal? _settlementPrice;
        private DateTimeOffset? _lastTradeTime;
        private WorkingBar? _active;

        public InstrumentState(
            InstrumentDefinition definition,
            ITradingCalendar? tradingCalendar)
        {
            _definition = definition;
            _calendar = new SessionCalendar(
                definition.TradingSessions,
                ChinaFuturesSessions.TimeZone,
                tradingCalendar);
        }

        public void ResetCumulativeBaseline()
        {
            _lastCumulativeVolume = null;
            _lastCumulativeTurnover = null;
            _active?.MarkGap();
        }

        public void SeedCumulativeBaseline(
            MarketDataEnvelope marketEvent)
        {
            if (marketEvent.Trade is { } trade)
            {
                _lastCumulativeVolume = trade.CumulativeVolume;
                _lastCumulativeTurnover = trade.CumulativeTurnover;
                _lastTradeTime = marketEvent.Header.ExchangeTime;
            }

            if (marketEvent.State is { } state)
            {
                _openInterest = state.OpenInterest ?? _openInterest;
                _settlementPrice = state.PreviousSettlement ?? _settlementPrice;
            }
        }

        public void RestoreRevision(
            DateTimeOffset start,
            int revision)
        {
            if (_active?.Start == start)
            {
                _active.RestoreRevision(revision);
            }
            else if (_completed.TryGetValue(start, out var completed))
            {
                completed.RestoreRevision(revision);
            }
        }

        public bool TryProcessTrade(
            in MarketDataEnvelope marketEvent,
            out BarTransition transition)
        {
            var trade = marketEvent.Trade ??
                throw new InvalidOperationException("Trade 事件缺少 Trade 数据。");
            var header = marketEvent.Header;
            if (!_calendar.TryResolve(header.ExchangeTime, out var session))
            {
                transition = default;
                return false;
            }

            var start = new DateTimeOffset(
                header.ExchangeTime.Year,
                header.ExchangeTime.Month,
                header.ExchangeTime.Day,
                header.ExchangeTime.Hour,
                header.ExchangeTime.Minute,
                0,
                header.ExchangeTime.Offset);

            MarketBar? completed = null;
            MarketBar? revised = null;
            if (_completed.TryGetValue(start, out var lateBar))
            {
                lateBar.Apply(
                    header.ExchangeTime,
                    trade.Price,
                    0,
                    0,
                    _openInterest,
                    true);
                revised = lateBar.ToMarketBar();
                transition = new BarTransition(false, null, revised);
                return true;
            }

            if (_lastTradeTime.HasValue && header.ExchangeTime < _lastTradeTime.Value)
            {
                throw new InvalidOperationException(
                    $"合约 {_definition.Id.Value} 的成交事件乱序。");
            }

            var volumeDelta = CalculateCumulativeDelta(
                trade.CumulativeVolume,
                ref _lastCumulativeVolume,
                out var volumeReset);
            var turnoverDelta = CalculateCumulativeDelta(
                trade.CumulativeTurnover,
                ref _lastCumulativeTurnover,
                out var turnoverReset);
            if (_active is { } active && active.Start != start)
            {
                active.Complete();
                completed = active.ToMarketBar();
                RememberCompleted(active);
            }

            if (_active is null || _active.Start != start)
            {
                _active = new WorkingBar(
                    _definition,
                    session.Session,
                    session.TradingDay,
                    start);
            }

            _active.Apply(
                header.ExchangeTime,
                trade.Price,
                volumeDelta,
                turnoverDelta,
                _openInterest,
                volumeReset || turnoverReset);

            _lastTradeTime = header.ExchangeTime;
            transition = new BarTransition(
                completed is not null,
                completed,
                revised);
            return completed is not null || revised is not null;
        }

        public bool TryProcessState(
            in MarketDataEnvelope marketEvent,
            out BarTransition transition)
        {
            var state = marketEvent.State ??
                throw new InvalidOperationException(
                    "InstrumentState 事件缺少 State 数据。");
            _openInterest = state.OpenInterest ?? _openInterest;
            _settlementPrice = state.PreviousSettlement ?? _settlementPrice;
            if (_active is { } active &&
                IsInMinute(marketEvent.Header.ExchangeTime, active.Start))
            {
                active.SetState(_openInterest, _settlementPrice);
            }

            var previousStart = FloorToMinute(marketEvent.Header.ExchangeTime);
            if (_completed.TryGetValue(previousStart, out var completed))
            {
                completed.SetState(_openInterest, _settlementPrice);
                transition = new BarTransition(
                    false,
                    null,
                    completed.ToMarketBar(revise: true));
                return true;
            }

            transition = default;
            return false;
        }

        public MarketBar? Flush()
        {
            if (_active is null)
            {
                return null;
            }

            _active.Complete();
            var result = _active.ToMarketBar();
            RememberCompleted(_active);
            return result;
        }

        private void RememberCompleted(WorkingBar bar)
        {
            _completed[bar.Start] = bar;
            var threshold = bar.Start - CompletedRetention;
            foreach (var key in _completed.Keys
                .Where(key => key < threshold)
                .ToArray())
            {
                _completed.Remove(key);
            }
        }

        private static long CalculateCumulativeDelta(
            long? cumulative,
            ref long? previous,
            out bool reset)
        {
            reset = false;
            if (!cumulative.HasValue)
            {
                return 0;
            }

            if (!previous.HasValue)
            {
                previous = cumulative.Value;
                return 0;
            }

            if (cumulative.Value < previous.Value)
            {
                reset = true;
                previous = cumulative.Value;
                return 0;
            }

            var delta = cumulative.Value - previous.Value;
            previous = cumulative.Value;
            return delta;
        }

        private static decimal CalculateCumulativeDelta(
            decimal? cumulative,
            ref decimal? previous,
            out bool reset)
        {
            reset = false;
            if (!cumulative.HasValue)
            {
                return 0;
            }

            if (!previous.HasValue)
            {
                previous = cumulative.Value;
                return 0;
            }

            if (cumulative.Value < previous.Value)
            {
                reset = true;
                previous = cumulative.Value;
                return 0;
            }

            var delta = cumulative.Value - previous.Value;
            previous = cumulative.Value;
            return delta;
        }

        private static bool IsInMinute(DateTimeOffset time, DateTimeOffset start) =>
            time >= start && time < start.AddMinutes(1);

        private static DateTimeOffset FloorToMinute(DateTimeOffset time) =>
            new(
                time.Year,
                time.Month,
                time.Day,
                time.Hour,
                time.Minute,
                0,
                time.Offset);
    }

    private sealed class WorkingBar
    {
        private readonly InstrumentId _instrument;
        private readonly DateOnly _tradingDay;
        private readonly string _sessionId;
        private readonly bool _isRegularSession;
        private decimal _open;
        private decimal _high;
        private decimal _low;
        private decimal _close;
        private bool _hasTrade;
        private decimal? _openInterest;
        private decimal? _settlementPrice;
        private DateTimeOffset? _firstTradeTime;
        private DateTimeOffset? _lastTradeTime;

        public WorkingBar(
            InstrumentDefinition instrument,
            TradingSession session,
            DateOnly tradingDay,
            DateTimeOffset start)
        {
            _instrument = instrument.Id;
            _tradingDay = tradingDay;
            _sessionId = session.Id;
            _isRegularSession = session.IsRegular;
            Start = start;
        }

        public DateTimeOffset Start { get; }

        public decimal Volume { get; private set; }

        public decimal QuoteVolume { get; private set; }

        public long TradeCount { get; private set; }

        public bool IsComplete { get; private set; }

        public bool HasGap { get; private set; }

        public int Revision { get; private set; }

        public void Apply(
            DateTimeOffset exchangeTime,
            decimal price,
            long volume,
            decimal turnover,
            decimal? openInterest,
            bool hasGap)
        {
            if (!_hasTrade)
            {
                _open = _high = _low = _close = price;
                _firstTradeTime = _lastTradeTime = exchangeTime;
                _hasTrade = true;
            }
            else
            {
                _high = Math.Max(_high, price);
                _low = Math.Min(_low, price);
                if (exchangeTime <= _firstTradeTime)
                {
                    _open = price;
                    _firstTradeTime = exchangeTime;
                }

                if (exchangeTime >= _lastTradeTime)
                {
                    _close = price;
                    _lastTradeTime = exchangeTime;
                }
            }

            Volume += Math.Max(volume, 0);
            QuoteVolume += Math.Max(turnover, 0);
            TradeCount++;
            _openInterest = openInterest ?? _openInterest;
            HasGap |= hasGap;
            if (IsComplete)
            {
                Revision++;
            }
        }

        public void SetState(decimal? openInterest, decimal? settlementPrice)
        {
            _openInterest = openInterest ?? _openInterest;
            _settlementPrice = settlementPrice ?? _settlementPrice;
        }

        public void Complete() => IsComplete = true;

        public void MarkGap()
        {
            HasGap = true;
        }

        public void RestoreRevision(int revision)
        {
            Revision = Math.Max(Revision, revision);
        }

        public MarketBar ToMarketBar(bool revise = false)
        {
            if (revise)
            {
                Revision++;
            }

            return new MarketBar(
                _instrument,
                BarResolution.Minute,
                _tradingDay,
                _sessionId,
                Start,
                Start.AddMinutes(1),
                _open,
                _high,
                _low,
                _close,
                Volume,
                QuoteVolume,
                TradeCount,
                _openInterest,
                _settlementPrice,
                IsComplete,
                _isRegularSession,
                HasGap,
                Revision,
                HasGap || Revision > 0 ? DataQuality.Corrected : DataQuality.Complete,
                SchemaVersion.Current);
        }
    }
}
