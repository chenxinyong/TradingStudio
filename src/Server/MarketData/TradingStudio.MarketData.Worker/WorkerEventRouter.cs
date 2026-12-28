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
    private long _rawQueueDrops;
    private long _barQueueDrops;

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
            // MD-03 回退策略：Raw 队列满时不抛异常、不触发分片重连；
            // 丢弃由 RawWriter 计数/健康降级，缺失序列由 MD-02 缺口超时记录。
            Interlocked.Increment(ref _rawQueueDrops);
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
        catch (Exception)
        {
            // 单合约/单事件聚合异常隔离：记录计数，不冒泡触发整分片重连。
            Interlocked.Increment(ref _aggregationErrors);
        }
    }

    internal MinuteBarAggregator Aggregator => _aggregator;

    public long DroppedConsumerEvents => _eventHub.GetMetrics().Dropped;

    public long AggregationErrors => Interlocked.Read(ref _aggregationErrors);

    public long RawQueueDrops => Interlocked.Read(ref _rawQueueDrops);

    public long BarQueueDrops => Interlocked.Read(ref _barQueueDrops);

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
            Interlocked.Increment(ref _barQueueDrops);
        }
    }
}
