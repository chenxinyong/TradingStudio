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

        var result = new List<MarketBar>();
        var source = resolution == BarResolution.Minute
            ? _minuteStore.ReadMinuteBarsAsync(
                instrument,
                start,
                end,
                cancellationToken)
            : _derivedStore.ReadDerivedBarsAsync(
                instrument,
                resolution,
                start,
                end,
                cancellationToken);
        await foreach (var bar in source.WithCancellation(cancellationToken))
        {
            result.Add(bar);
        }

        return result;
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
