using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;
using System.Runtime.CompilerServices;

namespace TradingStudio.MarketData.Consumer;

public sealed class InProcessMarketDataConsumer : IMarketDataConsumer
{
    private readonly MarketEventHub _hub;
    private readonly IMinuteBarStore _minuteStore;
    private readonly IDerivedBarStore _derivedStore;
    private readonly IInstrumentStore _instrumentStore;
    private readonly SemaphoreSlim _legacyReadGate = new(2, 2);
    private static readonly TimeSpan LegacyReadTimeout = TimeSpan.FromSeconds(10);

    public InProcessMarketDataConsumer(
        MarketEventHub hub,
        IMinuteBarStore minuteStore,
        IDerivedBarStore derivedStore,
        IInstrumentStore instrumentStore)
    {
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _minuteStore = minuteStore ?? throw new ArgumentNullException(nameof(minuteStore));
        _derivedStore = derivedStore ?? throw new ArgumentNullException(nameof(derivedStore));
        _instrumentStore = instrumentStore ??
            throw new ArgumentNullException(nameof(instrumentStore));
    }

    public ValueTask<MarketDataSchemaInfo> GetSchemaAsync(
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(new MarketDataSchemaInfo(
            1,
            1,
            Enum.GetNames<MarketEventKind>(),
            Enum.GetNames<BarResolution>(),
            ["json", "websocket", "signalr", "parquet"]));

    public async IAsyncEnumerable<MarketDataEnvelope> StreamAsync(
        InstrumentId? instrument,
        MarketEventKind? kind,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var subscription = _hub.Subscribe(instrument, kind);
        await foreach (var marketEvent in subscription.ReadAllAsync(cancellationToken))
        {
            yield return marketEvent;
        }
    }

    public async ValueTask<IReadOnlyList<MarketBar>> GetBarsAsync(
        InstrumentId instrument,
        BarResolution resolution,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        if (start >= end)
        {
            throw new ArgumentException("Start must be before end.", nameof(start));
        }

        if (!await _legacyReadGate.WaitAsync(
            LegacyReadTimeout,
            cancellationToken))
        {
            throw new TimeoutException(
                "旧 K 线查询等待并发许可超时。");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(LegacyReadTimeout);
        try
        {
            var result = new List<MarketBar>();
            var source = resolution == BarResolution.Minute
                ? _minuteStore.ReadMinuteBarsAsync(
                    instrument,
                    start,
                    end,
                    timeout.Token)
                : _derivedStore.ReadDerivedBarsAsync(
                    instrument,
                    resolution,
                    start,
                    end,
                    timeout.Token);
            try
            {
                await foreach (var bar in source.WithCancellation(timeout.Token))
                {
                    result.Add(bar);
                }
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"旧 K 线查询超过 {LegacyReadTimeout.TotalSeconds:0} 秒超时。");
            }

            return result;
        }
        finally
        {
            _legacyReadGate.Release();
        }
    }

    public ValueTask<IReadOnlyList<MarketInstrument>> GetInstrumentsAsync(
        string? exchange,
        string? product,
        string? symbol,
        CancellationToken cancellationToken) =>
        _instrumentStore.ReadInstrumentsAsync(
            exchange,
            product,
            symbol,
            cancellationToken);
}
