using System.Text;

namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed class CtpMdShardSet : IDisposable
{
    private readonly FtdcMdSession[] _sessions;
    private int _disposed;

    public CtpMdShardSet(
        CtpSettings settings,
        string flowRoot,
        int shardCount = 1,
        int queueCapacity = 100_000)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(flowRoot);
        if (shardCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(shardCount),
                shardCount,
                "Shard count must be positive.");
        }

        _sessions = new FtdcMdSession[shardCount];
        for (var index = 0; index < shardCount; index++)
        {
            var flowPath = Path.Combine(flowRoot, $"md-{index}");
            Directory.CreateDirectory(flowPath);
            _sessions[index] = new FtdcMdSession(settings, flowPath, queueCapacity);
        }
    }

    public int Count => _sessions.Length;

    public async ValueTask<IReadOnlyList<CtpLoginResult>> ConnectAsync(
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        return await Task.WhenAll(
            _sessions.Select(session => session.ConnectAsync(cancellationToken).AsTask()));
    }

    public async ValueTask<CtpTickSnapshot> SubscribeAsync(
        string instrumentId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        return await GetShard(instrumentId).SubscribeAsync(
            instrumentId,
            cancellationToken);
    }

    public async ValueTask SubscribeForAcknowledgmentAsync(
        string instrumentId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        await GetShard(instrumentId).SubscribeForAcknowledgmentAsync(
            instrumentId,
            cancellationToken);
    }

    public FtdcMdSession GetShard(string instrumentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        return _sessions[GetShardIndex(instrumentId, _sessions.Length)];
    }

    public static int GetShardIndex(string instrumentId, int shardCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        if (shardCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(shardCount));
        }

        unchecked
        {
            uint hash = 2166136261;
            foreach (var value in Encoding.UTF8.GetBytes(instrumentId.ToUpperInvariant()))
            {
                hash = (hash ^ value) * 16777619;
            }

            return (int)(hash % (uint)shardCount);
        }
    }

    public CtpMdMetrics GetMetrics(long normalized = 0, long rejected = 0)
    {
        var metrics = _sessions.Select(session => session.GetMetrics()).ToArray();
        return new CtpMdMetrics(
            metrics.Sum(value => value.Received),
            metrics.Sum(value => value.Queued),
            metrics.Sum(value => value.Dropped),
            normalized,
            rejected,
            metrics.Sum(value => value.QueueDepth),
            metrics
                .Where(value => value.LastReceivedTime.HasValue)
                .Select(value => value.LastReceivedTime!.Value)
                .DefaultIfEmpty()
                .Max())
        {
            PeakQueueDepth = metrics.Length == 0
                ? 0
                : metrics.Max(value => value.PeakQueueDepth),
            LastDroppedTime = metrics
                .Where(value => value.LastDroppedTime.HasValue)
                .Select(value => value.LastDroppedTime!.Value)
                .DefaultIfEmpty()
                .Max()
        };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var session in _sessions)
        {
            session.Dispose();
        }
    }
}
