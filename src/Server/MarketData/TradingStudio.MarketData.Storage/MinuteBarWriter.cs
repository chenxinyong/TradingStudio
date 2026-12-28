using System.Diagnostics;
using System.Threading.Channels;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Aggregation;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Storage;

public sealed class MinuteBarWriter : IAsyncDisposable
{
    private readonly IMinuteBarStore _store;
    private readonly DerivedBarRebuilder? _derivedRebuilder;
    private readonly Channel<MarketBar> _queue;
    private readonly Task _consumer;
    private readonly TaskCompletionSource _stop =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _queueCapacity;
    private readonly int _batchSize;
    private readonly TimeSpan _flushInterval;
    private long _enqueued;
    private long _written;
    private long _dropped;
    private long _failedBatches;
    private int _peakQueueDepth;
    private long _lastCommitTicks;
    private long _totalCommitTicks;
    private long _lastCommitAtTicks;
    private readonly Action<double, bool>? _batchCompleted;
    private long _lastBarTicks = DateTimeOffset.MinValue.Ticks;
    private int _pending;
    private int _disposed;
    private Exception? _failure;

    public MinuteBarWriter(
        IMinuteBarStore store,
        IDerivedBarStore? derivedStore = null,
        int queueCapacity = 10_000,
        int batchSize = 500,
        TimeSpan? flushInterval = null,
        InstrumentCatalog? catalog = null,
        ITradingCalendar? tradingCalendar = null,
        bool rebuildDerivedBars = true,
        Action<double, bool>? batchCompleted = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _batchCompleted = batchCompleted;
        if (queueCapacity <= 0 || batchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(queueCapacity),
                "Queue capacity and batch size must be positive.");
        }

        _queueCapacity = queueCapacity;
        _batchSize = batchSize;
        _flushInterval = flushInterval ?? TimeSpan.FromSeconds(1);
        _derivedRebuilder = derivedStore is null || !rebuildDerivedBars
            ? null
            : new DerivedBarRebuilder(
                store,
                derivedStore,
                catalog,
                tradingCalendar);
        _queue = Channel.CreateBounded<MarketBar>(
            new BoundedChannelOptions(queueCapacity)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false
            });
        _consumer = Task.Run(ConsumeAsync);
    }

    public bool TryWrite(in MarketBar bar)
    {
        if (_failure is not null || Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        var pending = Interlocked.Increment(ref _pending);
        if (pending <= _queueCapacity && _queue.Writer.TryWrite(bar))
        {
            Interlocked.Increment(ref _enqueued);
            UpdatePeakQueueDepth(_queue.Reader.Count);
            return true;
        }

        Interlocked.Decrement(ref _pending);
        Interlocked.Increment(ref _dropped);
        return false;
    }

    public DateTimeOffset? LastWrittenBarStart
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastBarTicks);
            return ticks == DateTimeOffset.MinValue.Ticks
                ? null
                : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    public RawMarketDataWriterMetrics GetMetrics() =>
        new(
            Interlocked.Read(ref _enqueued),
            Interlocked.Read(ref _written),
            Interlocked.Read(ref _dropped),
            0,
            _queue.Reader.Count,
            Volatile.Read(ref _failure))
        {
            PeakQueueDepth = Volatile.Read(ref _peakQueueDepth),
            FailedBatches = Interlocked.Read(ref _failedBatches),
            LastCommitMilliseconds = Interlocked.Read(ref _lastCommitTicks) / 1000d,
            TotalCommitMilliseconds = Interlocked.Read(ref _totalCommitTicks) / 1000d,
            LastCommitAt = Interlocked.Read(ref _lastCommitAtTicks) is var ticks &&
                ticks > 0
                    ? new DateTimeOffset(ticks, TimeSpan.Zero)
                    : null
        };

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.Writer.TryComplete();
        _stop.TrySetResult();
        await _consumer;
    }

    private async Task ConsumeAsync()
    {
        var batch = new List<MarketBar>(_batchSize);
        using var timer = new PeriodicTimer(_flushInterval);
        try
        {
            Task<bool>? timerTask = null;
            Task<bool>? readTask = null;
            while (true)
            {
                timerTask ??= timer.WaitForNextTickAsync().AsTask();
                readTask ??= _queue.Reader.WaitToReadAsync().AsTask();
                var completed = await Task.WhenAny(readTask, timerTask, _stop.Task);
                if (completed == _stop.Task)
                {
                    while (_queue.Reader.TryRead(out var remaining))
                    {
                        Interlocked.Decrement(ref _pending);
                        batch.Add(remaining);
                    }

                    await FlushAsync(batch);
                    return;
                }

                if (completed == readTask)
                {
                    if (!await readTask)
                    {
                        await FlushAsync(batch);
                        return;
                    }

                    readTask = null;
                    while (batch.Count < _batchSize &&
                           _queue.Reader.TryRead(out var bar))
                    {
                        Interlocked.Decrement(ref _pending);
                        batch.Add(bar);
                    }

                    if (batch.Count >= _batchSize)
                    {
                        await FlushAsync(batch);
                    }

                    continue;
                }

                await timerTask;
                timerTask = null;
                await FlushAsync(batch);
            }
        }
        catch (Exception exception)
        {
            Interlocked.CompareExchange(ref _failure, exception, null);
            throw;
        }
    }

    private async Task FlushAsync(List<MarketBar> batch)
    {
        if (batch.Count == 0)
        {
            return;
        }

        var latest = batch
            .GroupBy(bar => (bar.Instrument, bar.Start))
            .Select(group => group.OrderByDescending(bar => bar.Revision).First())
            .ToArray();
        var started = Stopwatch.GetTimestamp();
        try
        {
            await _store.UpsertMinuteBarsAsync(latest, CancellationToken.None);
        }
        catch
        {
            RecordBatchResult(started, succeeded: false);
            Interlocked.Increment(ref _failedBatches);
            throw;
        }

        RecordBatchResult(started, succeeded: true);
        if (_derivedRebuilder is not null)
        {
            foreach (var instrumentGroup in latest.GroupBy(bar => bar.Instrument))
            {
                if (_derivedRebuilder.CanRebuildTradingDay)
                {
                    foreach (var dayGroup in instrumentGroup.GroupBy(
                        bar => bar.TradingDay))
                    {
                        await _derivedRebuilder.RebuildTradingDayAsync(
                            instrumentGroup.Key,
                            dayGroup.Key,
                            CancellationToken.None);
                    }

                    continue;
                }

                var start = instrumentGroup.Min(bar => bar.Start).AddDays(-1);
                var end = instrumentGroup.Max(bar => bar.End).AddDays(1);
                await _derivedRebuilder.RebuildAsync(
                    instrumentGroup.Key,
                    start,
                    end,
                    CancellationToken.None);
            }
        }

        Interlocked.Add(ref _written, latest.Length);
        MonotonicTimestamp.UpdateMax(
            ref _lastBarTicks,
            latest.Max(bar => bar.Start).UtcTicks);
        batch.Clear();
    }

    private void RecordBatchResult(long started, bool succeeded)
    {
        var elapsedTicks = Stopwatch.GetElapsedTime(started).Ticks;
        Interlocked.Exchange(ref _lastCommitTicks, elapsedTicks / 10);
        Interlocked.Add(ref _totalCommitTicks, elapsedTicks / 10);
        Interlocked.Exchange(ref _lastCommitAtTicks, DateTimeOffset.UtcNow.UtcTicks);
        _batchCompleted?.Invoke(elapsedTicks / (double)TimeSpan.TicksPerSecond, succeeded);
    }

    private void UpdatePeakQueueDepth(int depth)
    {
        var current = Volatile.Read(ref _peakQueueDepth);
        while (depth > current)
        {
            var observed = Interlocked.CompareExchange(
                ref _peakQueueDepth,
                depth,
                current);
            if (observed == current)
            {
                return;
            }

            current = observed;
        }
    }
}
