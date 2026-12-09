using System.Threading.Channels;
using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed class CtpEventPipeline : IDisposable
{
    private readonly CtpMarketEventNormalizer _normalizer;
    private readonly HashSet<MarketDataSubscription> _subscriptions = [];
    private readonly object _sync = new();
    private readonly int _consumerCapacity;
    private long _eventsWritten;
    private long _dropped;
    private string? _lastError;
    private int _disposed;

    public CtpEventPipeline(
        CtpMarketEventNormalizer normalizer,
        int consumerCapacity = 10_000)
    {
        _normalizer = normalizer ?? throw new ArgumentNullException(nameof(normalizer));
        if (consumerCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(consumerCapacity),
                consumerCapacity,
                "Consumer capacity must be positive.");
        }

        _consumerCapacity = consumerCapacity;
    }

    public long EventsWritten => Interlocked.Read(ref _eventsWritten);

    public long Dropped => Interlocked.Read(ref _dropped);

    public string? LastError => Volatile.Read(ref _lastError);

    public MarketDataSubscription Subscribe()
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        var channel = Channel.CreateBounded<MarketDataEnvelope>(
            new BoundedChannelOptions(_consumerCapacity)
            {
                SingleWriter = true,
                SingleReader = false,
                FullMode = BoundedChannelFullMode.DropWrite
            });
        var subscription = new MarketDataSubscription(channel, Remove);
        lock (_sync)
        {
            _subscriptions.Add(subscription);
        }

        return subscription;
    }

    public bool TryProcess(in CtpTickSnapshot snapshot, out string? error)
    {
        var events = new List<MarketDataEnvelope>(3);
        if (!_normalizer.TryNormalize(snapshot, events, out error))
        {
            return false;
        }

        lock (_sync)
        {
            foreach (var subscription in _subscriptions)
            {
                foreach (var marketEvent in events)
                {
                    if (subscription.Channel.Reader.Count < _consumerCapacity &&
                        subscription.Channel.Writer.TryWrite(marketEvent))
                    {
                        Interlocked.Increment(ref _eventsWritten);
                    }
                    else
                    {
                        Interlocked.Increment(ref _dropped);
                    }
                }
            }
        }

        return true;
    }

    public async Task ConsumeAsync(
        FtdcMdSession session,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        await foreach (var snapshot in session.ReadAsync(cancellationToken))
        {
            if (!TryProcess(snapshot, out var error))
            {
                Volatile.Write(ref _lastError, error);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_sync)
        {
            foreach (var subscription in _subscriptions)
            {
                subscription.Channel.Writer.TryComplete();
            }

            _subscriptions.Clear();
        }
    }

    private void Remove(MarketDataSubscription subscription)
    {
        lock (_sync)
        {
            _subscriptions.Remove(subscription);
            subscription.Channel.Writer.TryComplete();
        }
    }
}
