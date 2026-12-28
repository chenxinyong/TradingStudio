using System.Diagnostics.Metrics;

namespace TradingStudio.MarketData.Observability;

/// <summary>
/// 行情平台的 OpenTelemetry 指标。计数器和 Histogram 由业务代码主动写入，
/// 队列/健康类指标由 <see cref="UpdatePipeline"/> 更新后由 ObservableGauge 读取。
/// </summary>
public sealed class MarketDataMetrics : IDisposable
{
    public const string MeterName = "MarketData";

    private readonly Meter _meter = new(MeterName, "1.0.0");
    private int _rawQueueDepth;
    private int _barQueueDepth;
    private long _lastTickUnixMilliseconds;
    private int _healthy;
    private long _checkpoint;
    private int _inSession;
    private int _rawQueueCapacity;
    private int _barQueueCapacity;
    private int _shardsExpected;
    private int _shardsConnected;
    private int _subscriptionsDesired;
    private int _subscriptionsActive;
    private int _instrumentsReceiving;
    private int _instrumentsStale;
    private int _instrumentsMissing;
    private long _maxEventLagMilliseconds;
    private long _barCoveragePpm;
    private int _ctpQueueDepth;
    private int _ctpQueuePeak;
    private int _rawQueuePeak;
    private int _barQueuePeak;
    private long _archivePeakWorkingSetBytes;
    private long _rawLastCommitUnixMilliseconds;
    private long _barLastCommitUnixMilliseconds;
    private int _rawReorderDepth;
    private readonly long _processStartTimeUnixSeconds =
        DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public MarketDataMetrics()
    {
        TicksReceived = _meter.CreateCounter<long>(
            "marketdata.ticks.received",
            "条",
            "接收的 Tick（Trade）数。");
        TicksRejected = _meter.CreateCounter<long>(
            "marketdata.ticks.rejected",
            "条",
            "拒绝的行情快照数。");
        EventsReceived = _meter.CreateCounter<long>(
            "marketdata.events.received",
            "条",
            "归一化后接收的行情事件数（Trade/Quote/State）。");
        Reconnects = _meter.CreateCounter<long>(
            "marketdata.reconnects",
            "次",
            "行情分片重连次数。");
        RawWritten = _meter.CreateCounter<long>(
            "marketdata.raw.written",
            "条",
            "Raw 行情事件写入数。");
        RawDropped = _meter.CreateCounter<long>(
            "marketdata.raw.dropped",
            "条",
            "Raw 行情队列丢弃数。");
        BarsWritten = _meter.CreateCounter<long>(
            "marketdata.bars.written",
            "条",
            "分钟线写入数。");
        BarsDropped = _meter.CreateCounter<long>(
            "marketdata.bars.dropped",
            "条",
            "分钟线队列丢弃数。");
        ArchiveDurationSeconds = _meter.CreateHistogram<double>(
            "marketdata.archive.duration",
            "秒",
            "归档单个交易日的耗时。");
        RawBatchCommitSeconds = _meter.CreateHistogram<double>(
            "marketdata.raw.batch.commit.duration",
            "秒",
            "Raw 批次提交耗时。");
        BarBatchCommitSeconds = _meter.CreateHistogram<double>(
            "marketdata.bars.batch.commit.duration",
            "秒",
            "分钟线批次提交耗时。");
        RecoveryDurationSeconds = _meter.CreateHistogram<double>(
            "marketdata.recovery.duration",
            "秒",
            "启动恢复耗时。");
        CtpTicksReceived = _meter.CreateCounter<long>(
            "marketdata.ctp.ticks.received",
            "条",
            "CTP 回调收到的快照数。");
        CtpTicksQueued = _meter.CreateCounter<long>(
            "marketdata.ctp.ticks.queued",
            "条",
            "CTP 回调成功入队的快照数。");
        CtpTicksDropped = _meter.CreateCounter<long>(
            "marketdata.ctp.ticks.dropped",
            "条",
            "CTP 回调队列满导致丢弃的快照数。");
        RawBatchFailed = _meter.CreateCounter<long>(
            "marketdata.raw.batch.failed",
            "次",
            "Raw 批次提交失败次数。");
        BarBatchFailed = _meter.CreateCounter<long>(
            "marketdata.bars.batch.failed",
            "次",
            "分钟线批次提交失败次数。");
        HubDropped = _meter.CreateCounter<long>(
            "marketdata.hub.dropped",
            "条",
            "MarketEventHub 订阅者队列满导致丢弃的事件数。");
        RouterErrors = _meter.CreateCounter<long>(
            "marketdata.router.errors",
            "次",
            "Router/聚合处理异常次数。");
        _meter.CreateObservableGauge(
            "marketdata.ctp.queue.depth",
            () => Volatile.Read(ref _ctpQueueDepth),
            "条",
            "当前 CTP 回调队列深度（各分片合计）。");
        _meter.CreateObservableGauge(
            "marketdata.ctp.queue.peak",
            () => Volatile.Read(ref _ctpQueuePeak),
            "条",
            "CTP 回调队列峰值深度。");
        _meter.CreateObservableGauge(
            "marketdata.raw.queue.peak",
            () => Volatile.Read(ref _rawQueuePeak),
            "条",
            "Raw 队列峰值深度。");
        _meter.CreateObservableGauge(
            "marketdata.bars.queue.peak",
            () => Volatile.Read(ref _barQueuePeak),
            "条",
            "分钟线队列峰值深度。");
        _meter.CreateObservableGauge(
            "marketdata.archive.peak_working_set.bytes",
            () => Interlocked.Read(ref _archivePeakWorkingSetBytes),
            "字节",
            "归档后观测的进程峰值工作集。");
        _meter.CreateObservableGauge(
            "marketdata.raw.last_commit.timestamp_seconds",
            () => Interlocked.Read(ref _rawLastCommitUnixMilliseconds) / 1000d,
            "秒",
            "Raw 最后成功批次提交时间（Unix 秒，0 表示尚无提交）。");
        _meter.CreateObservableGauge(
            "marketdata.bars.last_commit.timestamp_seconds",
            () => Interlocked.Read(ref _barLastCommitUnixMilliseconds) / 1000d,
            "秒",
            "分钟线最后成功批次提交时间（Unix 秒，0 表示尚无提交）。");
        _meter.CreateObservableGauge(
            "marketdata.raw.reorder.depth",
            () => Volatile.Read(ref _rawReorderDepth),
            "条",
            "Raw 乱序重排窗口深度（MD-02/Stage 3 引入；当前预留为 0）。");

        _meter.CreateObservableGauge(
            "marketdata.raw.queue.depth",
            () => Volatile.Read(ref _rawQueueDepth),
            "条",
            "Raw 行情写入队列深度。");
        _meter.CreateObservableGauge(
            "marketdata.bars.queue.depth",
            () => Volatile.Read(ref _barQueueDepth),
            "条",
            "分钟线写入队列深度。");
        _meter.CreateObservableGauge(
            "marketdata.last_tick.age",
            () =>
            {
                var last = Interlocked.Read(
                    ref _lastTickUnixMilliseconds);
                return last == 0
                    ? -1d
                    : (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - last)
                        / 1000d;
            },
            "秒",
            "最后一条行情距今秒数，-1 表示尚未收到行情。");
        _meter.CreateObservableGauge(
            "marketdata.worker.healthy",
            () => Volatile.Read(ref _healthy),
            null,
            "Worker 健康状态，1=健康，0=异常。");
        _meter.CreateObservableGauge(
            "marketdata.checkpoint",
            () => Interlocked.Read(ref _checkpoint),
            "条",
            "Raw 事件持久化 checkpoint。");
        _meter.CreateObservableGauge(
            "marketdata.in_session",
            () => Volatile.Read(ref _inSession),
            null,
            "是否处于交易时段，1=是，0=否。");
        _meter.CreateObservableGauge(
            "marketdata.raw.queue.capacity",
            () => Volatile.Read(ref _rawQueueCapacity),
            "条",
            "Raw 行情队列容量。");
        _meter.CreateObservableGauge(
            "marketdata.bars.queue.capacity",
            () => Volatile.Read(ref _barQueueCapacity),
            "条",
            "分钟线队列容量。");
        _meter.CreateObservableGauge(
            "marketdata.shards.expected",
            () => Volatile.Read(ref _shardsExpected),
            "个",
            "期望分片数。");
        _meter.CreateObservableGauge(
            "marketdata.shards.connected",
            () => Volatile.Read(ref _shardsConnected),
            "个",
            "已连接分片数。");
        _meter.CreateObservableGauge(
            "marketdata.subscriptions.desired",
            () => Volatile.Read(ref _subscriptionsDesired),
            "个",
            "期望订阅合约数。");
        _meter.CreateObservableGauge(
            "marketdata.subscriptions.active",
            () => Volatile.Read(ref _subscriptionsActive),
            "个",
            "已确认订阅合约数。");
        _meter.CreateObservableGauge(
            "marketdata.instruments.receiving",
            () => Volatile.Read(ref _instrumentsReceiving),
            "个",
            "近期收到行情的合约数。");
        _meter.CreateObservableGauge(
            "marketdata.instruments.stale",
            () => Volatile.Read(ref _instrumentsStale),
            "个",
            "超过新鲜度阈值未更新的合约数。");
        _meter.CreateObservableGauge(
            "marketdata.instruments.missing",
            () => Volatile.Read(ref _instrumentsMissing),
            "个",
            "从未收到行情的合约数。");
        _meter.CreateObservableGauge(
            "marketdata.event.lag",
            () =>
            {
                var milliseconds = Interlocked.Read(
                    ref _maxEventLagMilliseconds);
                return milliseconds / 1000d;
            },
            "秒",
            "本轮采集中最大的接收时间与交易所时间差。");
        _meter.CreateObservableGauge(
            "marketdata.bar.coverage",
            () => Interlocked.Read(ref _barCoveragePpm) / 1_000_000d,
            null,
            "最近一次每日质量报告的分钟覆盖率（0-1）。");
        _meter.CreateObservableGauge(
            "marketdata.process.start_time",
            () => _processStartTimeUnixSeconds,
            "秒",
            "Worker 进程启动时间（Unix 秒），用于识别进程重启。");
    }

    public Counter<long> TicksReceived { get; }

    public Counter<long> TicksRejected { get; }

    public Counter<long> EventsReceived { get; }

    public Counter<long> Reconnects { get; }

    public Counter<long> RawWritten { get; }

    public Counter<long> RawDropped { get; }

    public Counter<long> BarsWritten { get; }

    public Counter<long> BarsDropped { get; }

    public Histogram<double> ArchiveDurationSeconds { get; }

    public Histogram<double> RawBatchCommitSeconds { get; }

    public Histogram<double> BarBatchCommitSeconds { get; }

    public Histogram<double> RecoveryDurationSeconds { get; }

    public Counter<long> CtpTicksReceived { get; }

    public Counter<long> CtpTicksQueued { get; }

    public Counter<long> CtpTicksDropped { get; }

    public Counter<long> RawBatchFailed { get; }

    public Counter<long> BarBatchFailed { get; }

    public Counter<long> HubDropped { get; }

    public Counter<long> RouterErrors { get; }

    public void UpdateConfiguration(
        int rawQueueCapacity,
        int barQueueCapacity)
    {
        Volatile.Write(ref _rawQueueCapacity, rawQueueCapacity);
        Volatile.Write(ref _barQueueCapacity, barQueueCapacity);
    }

    public void UpdateUniverse(
        int desired,
        int active,
        int receiving,
        int stale,
        int missing,
        double maxEventLagSeconds)
    {
        Volatile.Write(ref _subscriptionsDesired, desired);
        Volatile.Write(ref _subscriptionsActive, active);
        Volatile.Write(ref _instrumentsReceiving, receiving);
        Volatile.Write(ref _instrumentsStale, stale);
        Volatile.Write(ref _instrumentsMissing, missing);
        Interlocked.Exchange(
            ref _maxEventLagMilliseconds,
            (long)Math.Round(
                Math.Max(0, maxEventLagSeconds) * 1000,
                MidpointRounding.AwayFromZero));
    }

    public void UpdateQuality(double coverage) =>
        Interlocked.Exchange(
            ref _barCoveragePpm,
            (long)Math.Round(
                Math.Clamp(coverage, 0, 1) * 1_000_000,
                MidpointRounding.AwayFromZero));

    public void UpdateCtpQueue(int queueDepth, int peakQueueDepth)
    {
        Volatile.Write(ref _ctpQueueDepth, queueDepth);
        Volatile.Write(ref _ctpQueuePeak, peakQueueDepth);
    }

    public void UpdateWriterPeaks(int rawQueuePeak, int barQueuePeak)
    {
        Volatile.Write(ref _rawQueuePeak, rawQueuePeak);
        Volatile.Write(ref _barQueuePeak, barQueuePeak);
    }

    public void UpdateArchivePeakWorkingSet(long bytes) =>
        Interlocked.Exchange(ref _archivePeakWorkingSetBytes, bytes);

    public void UpdateCommitTimes(
        DateTimeOffset? rawLastCommitAt,
        DateTimeOffset? barLastCommitAt)
    {
        Interlocked.Exchange(
            ref _rawLastCommitUnixMilliseconds,
            rawLastCommitAt?.ToUnixTimeMilliseconds() ?? 0);
        Interlocked.Exchange(
            ref _barLastCommitUnixMilliseconds,
            barLastCommitAt?.ToUnixTimeMilliseconds() ?? 0);
    }

    public void UpdateReorderDepth(int depth) =>
        Volatile.Write(ref _rawReorderDepth, depth);

    public void UpdatePipeline(
        int rawQueueDepth,
        int barQueueDepth,
        DateTimeOffset? lastTick,
        bool healthy,
        long checkpoint,
        bool inSession,
        int shardsExpected,
        int shardsConnected)
    {
        Volatile.Write(ref _rawQueueDepth, rawQueueDepth);
        Volatile.Write(ref _barQueueDepth, barQueueDepth);
        Interlocked.Exchange(
            ref _lastTickUnixMilliseconds,
            lastTick?.ToUnixTimeMilliseconds() ?? 0);
        Volatile.Write(ref _healthy, healthy ? 1 : 0);
        Interlocked.Exchange(ref _checkpoint, checkpoint);
        Volatile.Write(ref _inSession, inSession ? 1 : 0);
        Volatile.Write(ref _shardsExpected, shardsExpected);
        Volatile.Write(ref _shardsConnected, shardsConnected);
    }

    public void Dispose() => _meter.Dispose();
}
