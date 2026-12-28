using System.Globalization;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed class CtpMarketEventNormalizer
{
    private readonly InstrumentCatalog _catalog;
    private readonly Dictionary<InstrumentId, SessionCalendar> _calendars = [];
    private readonly Dictionary<InstrumentId, DateTimeOffset> _lastExchangeTimes = [];
    private readonly MarketEventSequence _sequence;
    private readonly ITradingCalendar? _tradingCalendar;

    public CtpMarketEventNormalizer(
        InstrumentCatalog catalog,
        MarketEventSequence? sequence = null,
        ITradingCalendar? tradingCalendar = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _sequence = sequence ?? new MarketEventSequence();
        _tradingCalendar = tradingCalendar;
    }

    public long Normalized { get; private set; }

    public long Rejected { get; private set; }

    public bool TryNormalize(
        in CtpTickSnapshot snapshot,
        List<MarketDataEnvelope> events,
        out string? error) =>
        TryNormalize(snapshot, events, out error, out _);

    public bool TryNormalize(
        in CtpTickSnapshot snapshot,
        List<MarketDataEnvelope> events,
        out string? error,
        out CtpNormalizationRejection rejection)
    {
        ArgumentNullException.ThrowIfNull(events);
        events.Clear();
        rejection = CtpNormalizationRejection.None;
        var found = !string.IsNullOrWhiteSpace(snapshot.ExchangeId)
            ? _catalog.TryGetSupplierMapping(
                "CTP",
                snapshot.ExchangeId,
                snapshot.InstrumentId,
                out var instrument)
            : _catalog.TryGetUniqueSupplierMapping(
                "CTP",
                snapshot.InstrumentId,
                out instrument);
        if (!found)
        {
            Rejected++;
            rejection = CtpNormalizationRejection.UnknownInstrument;
            error = $"找不到唯一的合约映射：" +
                $"{snapshot.ExchangeId}/{snapshot.InstrumentId}。";
            return false;
        }

        if (!TryParseExchangeTime(snapshot, out var exchangeTime) ||
            !TryGetCalendar(instrument).TryResolve(exchangeTime, out var sessionMatch))
        {
            Rejected++;
            rejection = CtpNormalizationRejection.OutOfSession;
            error = $"行情时间 {snapshot.ActionDay} {snapshot.UpdateTime} " +
                $"不在合约 {snapshot.InstrumentId} 的配置交易时段内。";
            return false;
        }

        if (!DateOnly.TryParseExact(
            snapshot.TradingDay,
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var tradingDay) ||
            tradingDay != sessionMatch.TradingDay)
        {
            Rejected++;
            rejection = CtpNormalizationRejection.TradingDayMismatch;
            error = $"CTP 交易日 {snapshot.TradingDay} 与解析出的交易日 " +
                $"{sessionMatch.TradingDay:yyyyMMdd} 不一致。";
            return false;
        }

        if (_lastExchangeTimes.TryGetValue(instrument.Id, out var previousTime) &&
            exchangeTime < previousTime)
        {
            Rejected++;
            rejection = CtpNormalizationRejection.OutOfOrder;
            error = $"合约 {snapshot.InstrumentId} 的行情乱序：" +
                $"{exchangeTime:O} 早于 {previousTime:O}。";
            return false;
        }

        // D-01 防护检查：多档 Depth 事件当前共享 (Sequence, Kind=Depth)，与 Raw 主键冲突；
        // 在 Raw 主键/事件键方案获批前拒绝此类快照并显式计数，避免静默写入失败。
        if (CountDepthLevels(snapshot) > 1)
        {
            Rejected++;
            rejection = CtpNormalizationRejection.DepthEventKeyConflict;
            error = $"合约 {snapshot.InstrumentId} 快照包含多个非零深度档位，" +
                "当前 Raw 主键不支持同快照多个 Depth 事件（D-01 防护）。";
            return false;
        }

        _lastExchangeTimes[instrument.Id] = exchangeTime;
        var sequence = _sequence.Next();
        AddTrade(events, snapshot, instrument.Id, exchangeTime, sequence);
        AddQuote(events, snapshot, instrument.Id, exchangeTime, sequence);
        AddDepth(events, snapshot, instrument.Id, exchangeTime, sequence);
        AddState(events, snapshot, instrument.Id, exchangeTime, sequence);
        for (var index = 0; index < events.Count; index++)
        {
            var item = events[index];
            events[index] = item with
            {
                Header = item.Header with
                {
                    EventIndex = index,
                    EventCount = events.Count
                }
            };
        }

        Normalized++;
        error = null;
        return true;
    }

    private void AddTrade(
        List<MarketDataEnvelope> events,
        CtpTickSnapshot snapshot,
        InstrumentId instrument,
        DateTimeOffset exchangeTime,
        long sequence)
    {
        if (TryDecimal(snapshot.LastPrice, out var price))
        {
            decimal? turnover = null;
            if (TryNonNegativeDecimal(snapshot.CumulativeTurnover, out var parsedTurnover))
            {
                turnover = parsedTurnover;
            }
            else if (snapshot.CumulativeVolume == 0)
            {
                turnover = 0m;
            }

            events.Add(new MarketDataEnvelope(
                Header(instrument, exchangeTime, snapshot.ReceivedTime, sequence, MarketEventKind.Trade),
                new TradeEvent(
                    price,
                    0,
                    snapshot.CumulativeVolume,
                    turnover,
                    TradeDirection.Unknown)));
        }
    }

    private void AddQuote(
        List<MarketDataEnvelope> events,
        CtpTickSnapshot snapshot,
        InstrumentId instrument,
        DateTimeOffset exchangeTime,
        long sequence)
    {
        if (snapshot.BidPrice > 0 ||
            snapshot.BidSize > 0 ||
            snapshot.AskPrice > 0 ||
            snapshot.AskSize > 0)
        {
            events.Add(new MarketDataEnvelope(
                Header(instrument, exchangeTime, snapshot.ReceivedTime, sequence, MarketEventKind.Quote),
                new QuoteEvent(
                    TryDecimal(snapshot.BidPrice, out var bidPrice) ? bidPrice : null,
                    snapshot.BidSize > 0 ? snapshot.BidSize : null,
                    TryDecimal(snapshot.AskPrice, out var askPrice) ? askPrice : null,
                    snapshot.AskSize > 0 ? snapshot.AskSize : null)));
        }
    }

    private void AddDepth(
        List<MarketDataEnvelope> events,
        CtpTickSnapshot snapshot,
        InstrumentId instrument,
        DateTimeOffset exchangeTime,
        long sequence)
    {
        AddDepthLevel(events, snapshot, instrument, exchangeTime, sequence, DepthSide.Bid, 2,
            snapshot.BidPrice2, snapshot.BidVolume2);
        AddDepthLevel(events, snapshot, instrument, exchangeTime, sequence, DepthSide.Bid, 3,
            snapshot.BidPrice3, snapshot.BidVolume3);
        AddDepthLevel(events, snapshot, instrument, exchangeTime, sequence, DepthSide.Bid, 4,
            snapshot.BidPrice4, snapshot.BidVolume4);
        AddDepthLevel(events, snapshot, instrument, exchangeTime, sequence, DepthSide.Bid, 5,
            snapshot.BidPrice5, snapshot.BidVolume5);
        AddDepthLevel(events, snapshot, instrument, exchangeTime, sequence, DepthSide.Ask, 2,
            snapshot.AskPrice2, snapshot.AskVolume2);
        AddDepthLevel(events, snapshot, instrument, exchangeTime, sequence, DepthSide.Ask, 3,
            snapshot.AskPrice3, snapshot.AskVolume3);
        AddDepthLevel(events, snapshot, instrument, exchangeTime, sequence, DepthSide.Ask, 4,
            snapshot.AskPrice4, snapshot.AskVolume4);
        AddDepthLevel(events, snapshot, instrument, exchangeTime, sequence, DepthSide.Ask, 5,
            snapshot.AskPrice5, snapshot.AskVolume5);
    }

    private void AddDepthLevel(
        List<MarketDataEnvelope> events,
        CtpTickSnapshot snapshot,
        InstrumentId instrument,
        DateTimeOffset exchangeTime,
        long sequence,
        DepthSide side,
        int level,
        double rawPrice,
        int rawSize)
    {
        if (rawPrice <= 0 && rawSize <= 0)
        {
            return;
        }

        var price = TryDecimal(rawPrice, out var parsedPrice) ? parsedPrice : 0m;
        var size = rawSize > 0 ? rawSize : 0;
        events.Add(new MarketDataEnvelope(
            Header(
                instrument,
                exchangeTime,
                snapshot.ReceivedTime,
                sequence,
                MarketEventKind.Depth),
            new DepthEvent(
                side,
                level,
                price,
                size,
                DepthOperation.Upsert)));
    }

    private void AddState(
        List<MarketDataEnvelope> events,
        CtpTickSnapshot snapshot,
        InstrumentId instrument,
        DateTimeOffset exchangeTime,
        long sequence)
    {
        events.Add(new MarketDataEnvelope(
            Header(
                instrument,
                exchangeTime,
                snapshot.ReceivedTime,
                sequence,
                MarketEventKind.InstrumentState),
            new InstrumentStateEvent(
                TryNonNegativeDecimal(snapshot.OpenInterest, out var openInterest) ? openInterest : null,
                TryDecimal(snapshot.PreviousSettlementPrice, out var settlement) ? settlement : null,
                TryDecimal(snapshot.UpperLimitPrice, out var upperLimit) ? upperLimit : null,
                TryDecimal(snapshot.LowerLimitPrice, out var lowerLimit) ? lowerLimit : null,
                TradingStatus.Open)));
    }

    private SessionCalendar TryGetCalendar(InstrumentDefinition instrument)
    {
        if (!_calendars.TryGetValue(instrument.Id, out var calendar))
        {
            calendar = new SessionCalendar(
                instrument.TradingSessions,
                ChinaFuturesSessions.TimeZone,
                _tradingCalendar);
            _calendars[instrument.Id] = calendar;
        }

        return calendar;
    }

    private static MarketEventHeader Header(
        InstrumentId instrument,
        DateTimeOffset exchangeTime,
        DateTimeOffset receiveTime,
        long sequence,
        MarketEventKind kind) =>
        new(
            instrument,
            exchangeTime,
            receiveTime,
            sequence,
            kind,
            "CTP",
            DataQuality.Complete);

    private static bool TryParseExchangeTime(
        in CtpTickSnapshot snapshot,
        out DateTimeOffset exchangeTime)
    {
        exchangeTime = default;
        if (!DateOnly.TryParseExact(
                snapshot.ActionDay,
                "yyyyMMdd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var actionDay) ||
            !TimeOnly.TryParseExact(
                snapshot.UpdateTime,
                "HH:mm:ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var updateTime) ||
            snapshot.UpdateMilliseconds is < 0 or > 999)
        {
            return false;
        }

        exchangeTime = new DateTimeOffset(
            actionDay.ToDateTime(updateTime).AddMilliseconds(snapshot.UpdateMilliseconds),
            ChinaFuturesSessions.TimeZone.BaseUtcOffset);
        return true;
    }

    private static int CountDepthLevels(in CtpTickSnapshot snapshot)
    {
        var count = 0;
        Count(snapshot.BidPrice2, snapshot.BidVolume2);
        Count(snapshot.BidPrice3, snapshot.BidVolume3);
        Count(snapshot.BidPrice4, snapshot.BidVolume4);
        Count(snapshot.BidPrice5, snapshot.BidVolume5);
        Count(snapshot.AskPrice2, snapshot.AskVolume2);
        Count(snapshot.AskPrice3, snapshot.AskVolume3);
        Count(snapshot.AskPrice4, snapshot.AskVolume4);
        Count(snapshot.AskPrice5, snapshot.AskVolume5);
        return count;

        void Count(double price, int size)
        {
            if (price > 0 || size > 0)
            {
                count++;
            }
        }
    }

    private static bool TryDecimal(double value, out decimal result)
    {
        if (!double.IsFinite(value) || value <= 0 || value >= 1_000_000_000_000_000)
        {
            result = default;
            return false;
        }

        result = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryNonNegativeDecimal(double value, out decimal result)
    {
        if (!double.IsFinite(value) || value < 0 || value >= 1_000_000_000_000_000)
        {
            result = default;
            return false;
        }

        result = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        return true;
    }
}
