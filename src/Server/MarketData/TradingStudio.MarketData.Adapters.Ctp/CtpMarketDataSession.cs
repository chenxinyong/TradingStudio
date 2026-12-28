using System.Runtime.CompilerServices;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed class CtpMarketDataSession : IMarketDataSession
{
    private const int DefaultMaxConsecutiveRejections = 100;

    private readonly int _maxConsecutiveRejections;
    private readonly FtdcMdSession _session;
    private readonly CtpMarketEventNormalizer _normalizer;
    private readonly CancellationTokenSource _disconnect = new();
    private string? _disconnectReason;
    private readonly Action<string>? _rejectedSnapshot;
    private int _consecutiveRejections;
    private int _disposed;

    public CtpMarketDataSession(
        CtpSettings settings,
        string flowPath,
        InstrumentCatalog catalog,
        Action<string>? rejectedSnapshot = null,
        MarketEventSequence? sequence = null,
        int maxConsecutiveRejections = DefaultMaxConsecutiveRejections,
        int subscriptionBatchSize = 100,
        ITradingCalendar? tradingCalendar = null,
        TimeSpan? subscriptionTimeout = null,
        TimeSpan? subscriptionBatchDelay = null)
    {
        if (maxConsecutiveRejections <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxConsecutiveRejections));
        }

        _maxConsecutiveRejections = maxConsecutiveRejections;
        var connectionEvents = new CtpSessionConnectionEvents();
        connectionEvents.StateChanged = changed =>
        {
            if (changed.State == SessionConnectionState.Disconnected)
            {
                Interlocked.Exchange(
                    ref _disconnectReason,
                    changed.Reason ?? "unknown");
                _disconnect.Cancel();
            }
        };
        _session = new FtdcMdSession(
            settings,
            flowPath,
            events: connectionEvents,
            subscriptionTimeout: subscriptionTimeout,
            subscriptionBatchSize: subscriptionBatchSize,
            subscriptionBatchDelay: subscriptionBatchDelay);
        _normalizer = new CtpMarketEventNormalizer(
            catalog ?? throw new ArgumentNullException(nameof(catalog)),
            sequence,
            tradingCalendar);
        _rejectedSnapshot = rejectedSnapshot;
    }

    public CtpMdMetrics GetMetrics() =>
        _session.GetMetrics(_normalizer.Normalized, _normalizer.Rejected);

    public async ValueTask ConnectAsync(CancellationToken cancellationToken) =>
        await _session.ConnectAsync(cancellationToken);

    public async ValueTask SubscribeAsync(
        string instrumentId,
        CancellationToken cancellationToken) =>
        await _session.SubscribeForAcknowledgmentAsync(
            instrumentId,
            cancellationToken);

    public async ValueTask UnsubscribeAsync(
        string instrumentId,
        CancellationToken cancellationToken) =>
        await _session.UnsubscribeForAcknowledgmentAsync(
            instrumentId,
            cancellationToken);

    public async ValueTask SubscribeManyAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken) =>
        await _session.SubscribeForAcknowledgmentAsync(
            instrumentIds,
            cancellationToken);

    public async ValueTask<IReadOnlyList<string>> SubscribeManyWithResultAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken) =>
        await _session.SubscribeForAcknowledgmentWithResultAsync(
            instrumentIds,
            cancellationToken);

    public async ValueTask UnsubscribeManyAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken) =>
        await _session.UnsubscribeForAcknowledgmentAsync(
            instrumentIds,
            cancellationToken);

    public async IAsyncEnumerable<MarketDataEnvelope> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _disconnect.Token);
        await using var reader = ReadSnapshots(linked.Token)
            .GetAsyncEnumerator(linked.Token);
        while (true)
        {
            bool hasNext;
            try
            {
                hasNext = await reader.MoveNextAsync();
            }
            catch (OperationCanceledException) when (
                _disconnect.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
            {
                throw new IOException(
                    $"The CTP market-data session disconnected: " +
                    $"{Volatile.Read(ref _disconnectReason) ?? "unknown"}");
            }

            if (!hasNext)
            {
                yield break;
            }

            var events = new List<MarketDataEnvelope>(3);
            if (!_normalizer.TryNormalize(
                reader.Current,
                events,
                out var error,
                out var rejection))
            {
                // 全市场订阅在夜盘会收到没有夜盘的合约快照；
                // 这是预期情况，不计入连续拒绝，也不应触发重连。
                if (rejection == CtpNormalizationRejection.OutOfSession)
                {
                    continue;
                }

                var rejected = Interlocked.Increment(ref _consecutiveRejections);
                _rejectedSnapshot?.Invoke(
                    error ?? "The snapshot was rejected.");
                if (rejected >= _maxConsecutiveRejections)
                {
                    throw new InvalidDataException(
                        $"CTP 行情会话连续拒绝 {rejected} 条快照" +
                        $"（最后错误：{error}），将触发重连。");
                }

                continue;
            }

            Interlocked.Exchange(ref _consecutiveRejections, 0);
            foreach (var marketEvent in events)
            {
                yield return marketEvent;
            }
        }
    }

    private IAsyncEnumerable<CtpTickSnapshot> ReadSnapshots(
        CancellationToken cancellationToken) =>
        _session.ReadAsync(cancellationToken);

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _session.Dispose();
            _disconnect.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}
