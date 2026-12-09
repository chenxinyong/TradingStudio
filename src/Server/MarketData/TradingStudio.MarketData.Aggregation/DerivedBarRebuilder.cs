using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Aggregation;

public sealed class DerivedBarRebuilder
{
    private readonly IMinuteBarStore _minuteStore;
    private readonly IDerivedBarStore _derivedStore;
    private readonly InstrumentCatalog? _catalog;
    private readonly ITradingCalendar? _tradingCalendar;
    private readonly DerivedBarAggregator _aggregator;

    public DerivedBarRebuilder(
        IMinuteBarStore minuteStore,
        IDerivedBarStore derivedStore,
        InstrumentCatalog? catalog = null,
        ITradingCalendar? tradingCalendar = null)
    {
        _minuteStore = minuteStore ?? throw new ArgumentNullException(nameof(minuteStore));
        _derivedStore = derivedStore ?? throw new ArgumentNullException(nameof(derivedStore));
        _catalog = catalog;
        _tradingCalendar = tradingCalendar;
        _aggregator = new DerivedBarAggregator(catalog, tradingCalendar);
    }

    public bool CanRebuildTradingDay => _catalog is not null;

    public ValueTask<IReadOnlyList<MarketBar>> RebuildAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        if (_catalog is not null)
        {
            throw new InvalidOperationException(
                "配置合约目录时请使用 RebuildTradingDayAsync。");
        }

        return RebuildRangeAsync(
            instrument,
            start,
            end,
            cancellationToken);
    }

    public async ValueTask<IReadOnlyList<MarketBar>> RebuildTradingDayAsync(
        InstrumentId instrument,
        DateOnly tradingDay,
        CancellationToken cancellationToken)
    {
        if (_catalog is null ||
            !_catalog.TryGet(instrument, out var definition))
        {
            throw new InvalidOperationException(
                $"合约 {instrument.Value} 不在合约目录中。");
        }

        var calendar = new SessionCalendar(
            definition.TradingSessions,
            ChinaFuturesSessions.TimeZone,
            _tradingCalendar);
        if (!calendar.TryGetTradingDayRange(
            tradingDay,
            out var start,
            out var end))
        {
            return [];
        }

        return await RebuildRangeAsync(
            instrument,
            start,
            end,
            cancellationToken);
    }

    private async ValueTask<IReadOnlyList<MarketBar>> RebuildRangeAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        start = MarketTime.FloorToMinute(start);
        end = MarketTime.FloorToMinute(end);
        if (start >= end)
        {
            return [];
        }

        var minutes = new List<MarketBar>();
        await foreach (var bar in _minuteStore.ReadMinuteBarsAsync(
            instrument,
            start,
            end,
            cancellationToken))
        {
            minutes.Add(bar);
        }

        var derived = _aggregator.Aggregate(minutes);
        foreach (var resolutionGroup in derived.GroupBy(bar => bar.Resolution))
        {
            await _derivedStore.ReplaceDerivedBarsAsync(
                instrument,
                resolutionGroup.Key,
                start,
                end,
                resolutionGroup.ToArray(),
                cancellationToken);
        }

        return derived;
    }
}
