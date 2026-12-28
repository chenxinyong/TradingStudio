using System.Diagnostics;
using System.Threading.Channels;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Storage;

public sealed class RawMarketDataWriter : IAsyncDisposable
{
    private readonly IRawMarketDataStore _store;
    private readonly string _sourceAdapterVersion;
    private readonly Channel<MarketDataEnvelope> _queue;
    private readonly int _batchSize;
    private readonly TimeSpan _flushInterval;
    private readonly Task _consumer;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TaskCompletionSource _stop =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _enqueued;
    private long _written;
    private long _dropped;
    private long _batches;
    private long _failedBatches;
    private int _peakQueueDepth;
    private long _lastCommitTicks;
    private long _totalCommitTicks;
    private long _lastCommitAtTicks;
    private readonly Action<double, bool>? _batchCompleted;
    private int _pending;
    private readonly int _queueCapacity;
    private Exception? _failure;
    private readonly bool _disposeStore;
    private readonly TimeSpan _snapshotGapTimeout;
    private const int SnapshotSchemaVersion = 2;
    private int _disposed;

    public RawMarketDataWriter(
        IRawMarketDataStore store,
        string sourceAdapterVersion,
        int queueCapacity = 100_000,
        int batchSize = 2_000,
        TimeSpan? flushInterval = null,
        bool disposeStore = true,
        Action<double, bool>? batchCompleted = null,
        TimeSpan? snapshotGapTimeout = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _batchCompleted = batchCompleted;
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceAdapterVersion);
        if (queueCapacity <= 0 || batchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(queueCapacity),
                "Queue capacity and batch size must be positive.");
        }

        _sourceAdapterVersion = sourceAdapterVersion;
        _disposeStore = disposeStore;
        _batchSize = batchSize;
        _queueCapacity = queueCapacity;
        _flushInterval = flushInterval ?? TimeSpan.FromSeconds(1);
        _snapshotGapTimeout = snapshotGapTimeout ?? TimeSpan.FromSeconds(5);
        if (_snapshotGapTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(snapshotGapTimeout));
        }
        _queue = Channel.CreateBounded<MarketDataEnvelope>(
            new BoundedChannelOptions(queueCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropWrite
            });
        _consumer = Task.Run(ConsumeAsync);
    }

    public bool TryWrite(in MarketDataEnvelope marketEvent)
    {
        if (_failure is not null || Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        var pending = Interlocked.Increment(ref _pending);
        if (pending <= _queueCapacity && _queue.Writer.TryWrite(marketEvent))
        {
            Interlocked.Increment(ref _enqueued);
            UpdatePeakQueueDepth(_queue.Reader.Count);
            return true;
        }

        Interlocked.Decrement(ref _pending);
        Interlocked.Increment(ref _dropped);
        return false;
    }

    public RawMarketDataWriterMetrics GetMetrics() =>
        new(
            Interlocked.Read(ref _enqueued),
            Interlocked.Read(ref _written),
            Interlocked.Read(ref _dropped),
            Interlocked.Read(ref _batches),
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
        if (_disposeStore)
        {
            await _store.DisposeAsync();
        }
        _shutdown.Dispose();
    }

    private async Task ConsumeAsync()
    {
        try
        {
            await _store.OpenAsync(_shutdown.Token);
            var nextSequence =
                (await _store.GetCheckpointAsync(_shutdown.Token) ?? 0) + 1;
            var pending = new Dictionary<long, PendingSnapshot>();
            var reorder = new SortedDictionary<long, PendingSnapshot>();
            var readyRecords = new List<RawMarketDataRecord>(_batchSize);
            var readyGaps = new List<RawMarketDataGap>();
            DateTimeOffset? gapSince = null;

            async Task FlushReadyAsync()
            {
                if (readyRecords.Count == 0 && readyGaps.Count == 0)
                {
                    return;
                }

                var checkpoint = nextSequence - 1;
                var events = readyRecords.ToArray();
                var gaps = readyGaps.ToArray();
                var started = Stopwatch.GetTimestamp();
                try
                {
                    await _store.WriteSnapshotBatchAsync(
                        new RawSnapshotWriteBatch(events, gaps, checkpoint),
                        _shutdown.Token);
                }
                catch
                {
                    RecordBatchResult(started, succeeded: false);
                    Interlocked.Increment(ref _failedBatches);
                    throw;
                }

                Interlocked.Add(ref _written, events.Length);
                Interlocked.Increment(ref _batches);
                RecordBatchResult(started, succeeded: true);
                readyRecords.Clear();
                readyGaps.Clear();
            }

            void UpdateGapTimer(DateTimeOffset now)
            {
                if (reorder.Count > 0 && !reorder.ContainsKey(nextSequence))
                {
                    gapSince ??= now;
                }
                else
                {
                    gapSince = null;
                }
            }

            async Task DrainContiguousAsync()
            {
                while (reorder.Remove(nextSequence, out var snapshot))
                {
                    if (readyRecords.Count > 0 &&
                        readyRecords.Count + snapshot.Events.Count > _batchSize)
                    {
                        await FlushReadyAsync();
                    }

                    foreach (var index in snapshot.Events.Keys.OrderBy(value => value))
                    {
                        readyRecords.Add(ToRecord(snapshot.Events[index]));
                    }

                    nextSequence++;
                }

                UpdateGapTimer(DateTimeOffset.UtcNow);
            }

            void ProcessEvent(MarketDataEnvelope marketEvent)
            {
                var header = marketEvent.Header;
                if (header.Sequence < nextSequence)
                {
                    return;
                }

                if (header.EventCount <= 0)
                {
                    reorder.TryAdd(
                        header.Sequence,
                        new PendingSnapshot(
                            header.Sequence,
                            header.Instrument,
                            1,
                            new Dictionary<int, MarketDataEnvelope> { [0] = marketEvent }));
                    return;
                }

                if (!pending.TryGetValue(header.Sequence, out var snapshot))
                {
                    snapshot = new PendingSnapshot(
                        header.Sequence,
                        header.Instrument,
                        header.EventCount,
                        new Dictionary<int, MarketDataEnvelope>());
                    pending[header.Sequence] = snapshot;
                }

                if (header.EventIndex < 0 || header.EventIndex >= header.EventCount)
                {
                    pending.Remove(header.Sequence);
                    readyGaps.Add(new RawMarketDataGap(
                        header.Sequence,
                        header.Instrument,
                        "RawWriter",
                        "InvalidEventIndex",
                        DateTimeOffset.UtcNow,
                        $"EventIndex={header.EventIndex}, EventCount={header.EventCount}"));
                    return;
                }

                snapshot.Events.TryAdd(header.EventIndex, marketEvent);
                if (snapshot.Events.Count == snapshot.Expected)
                {
                    pending.Remove(header.Sequence);
                    reorder[header.Sequence] = snapshot;
                }
            }

            async Task CheckGapTimeoutAsync()
            {
                if (gapSince is not { } since ||
                    DateTimeOffset.UtcNow - since < _snapshotGapTimeout)
                {
                    return;
                }

                var sequence = nextSequence;
                InstrumentId? instrument = null;
                var reason = "MissingSnapshot";
                if (pending.Remove(sequence, out var incomplete))
                {
                    instrument = incomplete.Instrument;
                    reason = "IncompleteSnapshot";
                }

                readyGaps.Add(new RawMarketDataGap(
                    sequence,
                    instrument,
                    "RawWriter",
                    reason,
                    DateTimeOffset.UtcNow,
                    null));
                nextSequence++;
                gapSince = null;
                await DrainContiguousAsync();
                await FlushReadyAsync();
            }

            using var timer = new PeriodicTimer(_flushInterval);
            Task<bool>? timerTask = null;
            Task<bool>? readTask = null;
            while (true)
            {
                timerTask ??= timer.WaitForNextTickAsync(_shutdown.Token).AsTask();
                readTask ??= _queue.Reader
                    .WaitToReadAsync(_shutdown.Token)
                    .AsTask();
                var completed = await Task.WhenAny(readTask, timerTask, _stop.Task);
                if (completed == _stop.Task)
                {
                    while (_queue.Reader.TryRead(out var remaining))
                    {
                        Interlocked.Decrement(ref _pending);
                        ProcessEvent(remaining);
                    }

                    await DrainContiguousAsync();
                    await CheckGapTimeoutAsync();
                    await FlushReadyAsync();
                    return;
                }

                if (completed == readTask)
                {
                    if (!await readTask)
                    {
                        await DrainContiguousAsync();
                        await FlushReadyAsync();
                        return;
                    }

                    readTask = null;
                    while (_queue.Reader.TryRead(out var marketEvent))
                    {
                        Interlocked.Decrement(ref _pending);
                        ProcessEvent(marketEvent);
                    }

                    await DrainContiguousAsync();
                    if (readyRecords.Count >= _batchSize)
                    {
                        await FlushReadyAsync();
                    }

                    continue;
                }

                await timerTask;
                timerTask = null;
                await CheckGapTimeoutAsync();
                await FlushReadyAsync();
                if (_queue.Reader.Completion.IsCompleted &&
                    !_queue.Reader.TryPeek(out _))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            Interlocked.CompareExchange(ref _failure, exception, null);
            throw;
        }
    }

    private sealed class PendingSnapshot
    {
        public PendingSnapshot(
            long sequence,
            InstrumentId instrument,
            int expected,
            Dictionary<int, MarketDataEnvelope> events)
        {
            Sequence = sequence;
            Instrument = instrument;
            Expected = expected;
            Events = events;
        }

        public long Sequence { get; }

        public InstrumentId Instrument { get; }

        public int Expected { get; }

        public Dictionary<int, MarketDataEnvelope> Events { get; }

        public int Count => Events.Count;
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

    private RawMarketDataRecord ToRecord(MarketDataEnvelope marketEvent) =>
        new(
            marketEvent,
            marketEvent.Header.EventCount > 0
                ? SnapshotSchemaVersion
                : SchemaVersion.Current,
            "market-data-raw-writer",
            _sourceAdapterVersion);
}
