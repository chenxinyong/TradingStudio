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
    private int _pending;
    private readonly int _queueCapacity;
    private Exception? _failure;
    private readonly bool _disposeStore;
    private int _disposed;

    public RawMarketDataWriter(
        IRawMarketDataStore store,
        string sourceAdapterVersion,
        int queueCapacity = 100_000,
        int batchSize = 2_000,
        TimeSpan? flushInterval = null,
        bool disposeStore = true)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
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
            Volatile.Read(ref _failure));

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
            var batch = new List<RawMarketDataRecord>(_batchSize);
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
                        batch.Add(ToRecord(remaining));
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
                    MarketDataEnvelope marketEvent;
                    while (batch.Count < _batchSize &&
                           _queue.Reader.TryRead(out marketEvent))
                    {
                        Interlocked.Decrement(ref _pending);
                        batch.Add(ToRecord(marketEvent));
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

    private async Task FlushAsync(List<RawMarketDataRecord> batch)
    {
        if (batch.Count == 0)
        {
            return;
        }

        await _store.WriteRawBatchAsync(batch.ToArray(), _shutdown.Token);
        Interlocked.Add(ref _written, batch.Count);
        Interlocked.Increment(ref _batches);
        batch.Clear();
    }

    private RawMarketDataRecord ToRecord(MarketDataEnvelope marketEvent) =>
        new(
            marketEvent,
            SchemaVersion.Current,
            "market-data-raw-writer",
            _sourceAdapterVersion);
}
