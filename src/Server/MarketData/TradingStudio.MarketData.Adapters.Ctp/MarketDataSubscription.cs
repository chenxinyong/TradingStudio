using System.Threading.Channels;
using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed class MarketDataSubscription : IDisposable
{
    private readonly Action<MarketDataSubscription> _dispose;
    private int _disposed;

    internal MarketDataSubscription(
        Channel<MarketDataEnvelope> channel,
        Action<MarketDataSubscription> dispose)
    {
        Channel = channel;
        _dispose = dispose;
    }

    internal Channel<MarketDataEnvelope> Channel { get; }

    public ChannelReader<MarketDataEnvelope> Reader => Channel.Reader;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _dispose(this);
        }
    }
}
