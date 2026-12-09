using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Core;

public sealed class MarketEventHub : IDisposable
{
    private readonly ConcurrentDictionary<MarketEventSubscription, byte> _subscriptions = new();
    private readonly int _capacity;
    private int _disposed;
    private long _published;
    private long _dropped;

    public MarketEventHub(int capacity = 10_000)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _capacity = capacity;
    }

    public MarketEventSubscription Subscribe(
        InstrumentId? instrument = null,
        MarketEventKind? kind = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var channel = Channel.CreateBounded<MarketDataEnvelope>(
            new BoundedChannelOptions(_capacity)
            {
                SingleWriter = false,
                SingleReader = false,
                FullMode = BoundedChannelFullMode.Wait
            });
        var subscription = new MarketEventSubscription(
            channel,
            instrument,
            kind,
            Remove);
        _subscriptions[subscription] = 0;
        return subscription;
    }

    public bool Publish(in MarketDataEnvelope marketEvent)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var dropped = false;
        foreach (var subscription in _subscriptions.Keys)
        {
            if (!subscription.Matches(marketEvent))
            {
                continue;
            }

            if (!subscription.Channel.Writer.TryWrite(marketEvent))
            {
                dropped = true;
                Interlocked.Increment(ref _dropped);
            }
        }

        Interlocked.Increment(ref _published);
        return !dropped;
    }

    public (long Published, long Dropped) GetMetrics() =>
        (Interlocked.Read(ref _published), Interlocked.Read(ref _dropped));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var subscription in _subscriptions.Keys)
        {
            subscription.Channel.Writer.TryComplete();
        }

        _subscriptions.Clear();
    }

    private void Remove(MarketEventSubscription subscription)
    {
        _subscriptions.TryRemove(subscription, out _);
        subscription.Channel.Writer.TryComplete();
    }
}

public sealed class MarketEventSubscription : IDisposable
{
    private readonly InstrumentId? _instrument;
    private readonly MarketEventKind? _kind;
    private readonly Action<MarketEventSubscription> _dispose;
    private int _disposed;

    internal MarketEventSubscription(
        Channel<MarketDataEnvelope> channel,
        InstrumentId? instrument,
        MarketEventKind? kind,
        Action<MarketEventSubscription> dispose)
    {
        Channel = channel;
        _instrument = instrument;
        _kind = kind;
        _dispose = dispose;
    }

    internal Channel<MarketDataEnvelope> Channel { get; }

    public IAsyncEnumerable<MarketDataEnvelope> ReadAllAsync(
        CancellationToken cancellationToken) =>
        Channel.Reader.ReadAllAsync(cancellationToken);

    internal bool Matches(in MarketDataEnvelope marketEvent) =>
        (!_instrument.HasValue ||
         marketEvent.Header.Instrument == _instrument.Value) &&
        (!_kind.HasValue || marketEvent.Header.Kind == _kind.Value);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _dispose(this);
        }
    }
}
