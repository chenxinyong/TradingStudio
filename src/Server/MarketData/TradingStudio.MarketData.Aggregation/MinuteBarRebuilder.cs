using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Aggregation;

public sealed class MinuteBarRebuilder
{
    private readonly InstrumentCatalog _catalog;
    private readonly IRawMarketDataStore _rawStore;
    private readonly IMinuteBarStore _barStore;
    private readonly ITradingCalendar? _tradingCalendar;

    public MinuteBarRebuilder(
        InstrumentCatalog catalog,
        IRawMarketDataStore rawStore,
        IMinuteBarStore barStore,
        ITradingCalendar? tradingCalendar = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _rawStore = rawStore ?? throw new ArgumentNullException(nameof(rawStore));
        _barStore = barStore ?? throw new ArgumentNullException(nameof(barStore));
        _tradingCalendar = tradingCalendar;
    }

    public async ValueTask<MinuteBarRebuildResult> RebuildAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        if (!_catalog.TryGet(instrument, out _))
        {
            throw new InvalidOperationException(
                $"合约 {instrument.Value} 不在合约目录中。");
        }

        if (start >= end)
        {
            throw new ArgumentException("开始时间必须早于结束时间。", nameof(start));
        }

        start = MarketTime.FloorToMinute(start);
        end = MarketTime.FloorToMinute(end);
        if (start >= end)
        {
            throw new ArgumentException(
                "开始和结束时间必须至少覆盖一个完整分钟。",
                nameof(start));
        }

        var records = new List<RawMarketDataRecord>();
        await foreach (var record in _rawStore.ReplayAsync(
            instrument,
            start,
            end,
            cancellationToken))
        {
            records.Add(record);
        }

        var unique = records
            .GroupBy(record => (
                record.Event.Header.Instrument,
                record.Event.Header.Sequence,
                record.Event.Header.Kind))
            .Select(group => group.First())
            .OrderBy(record => record.Event.Header.ExchangeTime)
            .ThenBy(record => record.Event.Header.Sequence)
            .ThenBy(record => GetEventOrder(record.Event.Header.Kind))
            .ToArray();
        var existing = new Dictionary<DateTimeOffset, MarketBar>();
        await foreach (var bar in _barStore.ReadMinuteBarsAsync(
            instrument,
            start,
            end,
            cancellationToken))
        {
            existing[bar.Start] = bar;
        }

        var aggregator = new MinuteBarAggregator(
            _catalog,
            _tradingCalendar);
        var rebuilt = new Dictionary<DateTimeOffset, MarketBar>();
        foreach (var record in unique)
        {
            if (!aggregator.TryProcess(record.Event, out var transition))
            {
                continue;
            }

            if (transition.CompletedBar is { } completed)
            {
                rebuilt[completed.Start] = completed;
            }

            if (transition.RevisedBar is { } revised)
            {
                rebuilt[revised.Start] = revised;
            }
        }

        foreach (var bar in aggregator.Flush())
        {
            rebuilt[bar.Start] = bar;
        }

        var replacement = rebuilt.Values
            .OrderBy(bar => bar.Start)
            .Select(bar =>
                existing.TryGetValue(bar.Start, out var previous)
                    ? bar with
                    {
                        Revision = previous.Revision + 1,
                        Quality = DataQuality.Corrected
                    }
                    : bar)
            .ToArray();
        await _barStore.ReplaceMinuteBarsAsync(
            instrument,
            start,
            end,
            replacement,
            cancellationToken);
        return new MinuteBarRebuildResult(
            records.Count,
            records.Count - unique.Length,
            replacement.Length);
    }

    private static int GetEventOrder(MarketEventKind kind) =>
        kind switch
        {
            MarketEventKind.Trade => 0,
            MarketEventKind.Quote => 1,
            MarketEventKind.Depth => 2,
            MarketEventKind.InstrumentState => 3,
            _ => 4
        };
}
