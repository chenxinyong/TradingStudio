using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Aggregation;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Worker;

public sealed class WorkerRecoveryService
{
    private readonly InstrumentCatalog _catalog;
    private readonly IRawMarketDataStore _rawStore;
    private readonly IMinuteBarStore _minuteStore;
    private readonly IDerivedBarStore _derivedStore;
    private readonly ITradingCalendar? _tradingCalendar;

    public WorkerRecoveryService(
        InstrumentCatalog catalog,
        IRawMarketDataStore rawStore,
        IMinuteBarStore minuteStore,
        IDerivedBarStore derivedStore,
        ITradingCalendar? tradingCalendar = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _rawStore = rawStore ?? throw new ArgumentNullException(nameof(rawStore));
        _minuteStore = minuteStore ?? throw new ArgumentNullException(nameof(minuteStore));
        _derivedStore = derivedStore ?? throw new ArgumentNullException(nameof(derivedStore));
        _tradingCalendar = tradingCalendar;
    }

    public async ValueTask<int> RecoverAsync(
        IReadOnlyCollection<SubscriptionPlanItem> plan,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        start = MarketTime.FloorToMinute(start);
        end = MarketTime.FloorToMinute(end);
        if (start >= end)
        {
            return 0;
        }

        var rebuilt = 0;
        var minuteRebuilder = new MinuteBarRebuilder(
            _catalog,
            _rawStore,
            _minuteStore,
            _tradingCalendar);
        var derivedRebuilder = new DerivedBarRebuilder(
            _minuteStore,
            _derivedStore,
            _catalog,
            _tradingCalendar);
        foreach (var item in plan)
        {
            var hasRaw = false;
            await foreach (var _ in _rawStore.ReplayAsync(
                item.Definition.Id,
                start,
                end,
                cancellationToken))
            {
                hasRaw = true;
                break;
            }

            if (!hasRaw)
            {
                continue;
            }

            var minuteResult = await minuteRebuilder.RebuildAsync(
                item.Definition.Id,
                start,
                end,
                cancellationToken);
            var tradingDays = new HashSet<DateOnly>();
            await foreach (var bar in _minuteStore.ReadMinuteBarsAsync(
                item.Definition.Id,
                start,
                end,
                cancellationToken))
            {
                tradingDays.Add(bar.TradingDay);
            }

            foreach (var tradingDay in tradingDays.OrderBy(day => day))
            {
                await derivedRebuilder.RebuildTradingDayAsync(
                    item.Definition.Id,
                    tradingDay,
                    cancellationToken);
            }

            rebuilt += minuteResult.BarsReplaced;
        }

        return rebuilt;
    }

    public async ValueTask HydrateAsync(
        MinuteBarAggregator aggregator,
        IReadOnlyCollection<SubscriptionPlanItem> plan,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(aggregator);
        foreach (var item in plan)
        {
            RawMarketDataRecord? lastTrade = null;
            RawMarketDataRecord? lastState = null;
            var activeEvents = new List<MarketDataEnvelope>();
            var activeStart = new DateTimeOffset(
                end.Year,
                end.Month,
                end.Day,
                end.Hour,
                end.Minute,
                0,
                end.Offset);
            await foreach (var record in _rawStore.ReplayAsync(
                item.Definition.Id,
                start,
                end,
                cancellationToken))
            {
                if (record.Event.Header.ExchangeTime < activeStart)
                {
                    if (record.Event.Header.Kind == MarketEventKind.Trade)
                    {
                        lastTrade = record;
                    }
                    else if (
                        record.Event.Header.Kind ==
                        MarketEventKind.InstrumentState)
                    {
                        lastState = record;
                    }
                }
                else
                {
                    activeEvents.Add(record.Event);
                }
            }

            if (lastTrade.HasValue)
            {
                aggregator.SeedCumulativeBaseline(lastTrade.Value.Event);
            }

            if (lastState.HasValue)
            {
                aggregator.SeedCumulativeBaseline(lastState.Value.Event);
            }

            foreach (var marketEvent in activeEvents)
            {
                aggregator.TryProcess(marketEvent, out _);
            }

            await foreach (var bar in _minuteStore.ReadMinuteBarsAsync(
                item.Definition.Id,
                start,
                end,
                cancellationToken))
            {
                aggregator.RestoreRevision(
                    item.Definition.Id,
                    bar.Start,
                    bar.Revision);
            }
        }
    }
}
