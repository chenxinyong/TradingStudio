using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Aggregation;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Storage;

namespace TradingStudio.MarketData.Worker;

public sealed class WorkerEventRouter
{
    private readonly RawMarketDataWriter _rawWriter;
    private readonly MinuteBarWriter _barWriter;
    private readonly MarketEventHub _eventHub;
    private readonly MinuteBarAggregator _aggregator;
    private readonly object _aggregationGate = new();
    private long _aggregationErrors;

    public WorkerEventRouter(
        RawMarketDataWriter rawWriter,
        MinuteBarWriter barWriter,
        MarketEventHub eventHub,
        InstrumentCatalog catalog,
        ITradingCalendar? tradingCalendar = null)
    {
        _rawWriter = rawWriter ?? throw new ArgumentNullException(nameof(rawWriter));
        _barWriter = barWriter ?? throw new ArgumentNullException(nameof(barWriter));
        _eventHub = eventHub ?? throw new ArgumentNullException(nameof(eventHub));
        _aggregator = new MinuteBarAggregator(
            catalog ?? throw new ArgumentNullException(nameof(catalog)),
            tradingCalendar);
    }

    public void Route(in MarketDataEnvelope marketEvent)
    {
        if (!_rawWriter.TryWrite(marketEvent))
        {
            throw new IOException(
                "Raw 行情写入器拒绝了事件。");
        }

        _eventHub.Publish(marketEvent);
        try
        {
            lock (_aggregationGate)
            {
                if (_aggregator.TryProcess(marketEvent, out var transition))
                {
                    WriteBar(transition.CompletedBar);
                    WriteBar(transition.RevisedBar);
                }
            }
        }
        catch
        {
            Interlocked.Increment(ref _aggregationErrors);
            throw;
        }
    }

    internal MinuteBarAggregator Aggregator => _aggregator;

    public long DroppedConsumerEvents => _eventHub.GetMetrics().Dropped;

    public long AggregationErrors => Interlocked.Read(ref _aggregationErrors);

    public void ResetCumulativeBaseline(InstrumentId instrument)
    {
        lock (_aggregationGate)
        {
            _aggregator.ResetCumulativeBaseline(instrument);
        }
    }

    public void Flush()
    {
        lock (_aggregationGate)
        {
            foreach (var bar in _aggregator.Flush())
            {
                WriteBar(bar);
            }
        }
    }

    private void WriteBar(MarketBar? bar)
    {
        if (bar.HasValue && !_barWriter.TryWrite(bar.Value))
        {
            throw new IOException(
                "分钟线写入器拒绝了 K 线。");
        }
    }
}
