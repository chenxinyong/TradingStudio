using System.Collections.Concurrent;
using System.Text.Json;
using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Worker;

public sealed class WorkerHealth
{
    private int _state = (int)SessionConnectionState.Stopped;
    private Exception? _failure;
    private long _checkpoint;
    private long _written;
    private long _dropped;
    private int _activeInstruments;
    private int _rawQueueDepth;
    private int _barQueueDepth;
    private long _lastTickTicks = DateTimeOffset.MinValue.Ticks;
    private long _lastBarTicks = DateTimeOffset.MinValue.Ticks;
    private long _reconnects;
    private long _rejectedSnapshots;
    private int _lastArchivedDayNumber;
    private string? _connectionReason;
    private readonly ConcurrentDictionary<int, SessionConnectionState> _shardStates = new();
    private int _expectedShardCount;
    private int _desiredSubscriptions;
    private int _activeSubscriptions;
    private int _receivingInstruments;
    private int _staleInstruments;
    private int _missingInstruments;

    public void SetExpectedShardCount(int count)
    {
        Interlocked.Exchange(ref _expectedShardCount, count);
    }

    public void SetConnection(ConnectionStateChanged changed) =>
        SetConnection(0, changed);

    public void SetConnection(int shard, ConnectionStateChanged changed)
    {
        _shardStates[shard] = changed.State;
        Volatile.Write(ref _state, (int)changed.State);
        Interlocked.Exchange(ref _connectionReason, changed.Reason);
        if (changed.State == SessionConnectionState.Reconnecting)
        {
            Interlocked.Increment(ref _reconnects);
        }
    }

    public void SetPersistence(long checkpoint, long written, long dropped)
    {
        Interlocked.Exchange(ref _checkpoint, checkpoint);
        Interlocked.Exchange(ref _written, written);
        Interlocked.Exchange(ref _dropped, dropped);
    }

    public void SetFailure(Exception failure)
    {
        Interlocked.Exchange(ref _failure, failure);
    }

    public void SetPipeline(
        int activeInstruments,
        int rawQueueDepth,
        int barQueueDepth,
        DateTimeOffset? lastTick,
        DateTimeOffset? lastBar)
    {
        Interlocked.Exchange(ref _activeInstruments, activeInstruments);
        Interlocked.Exchange(ref _rawQueueDepth, rawQueueDepth);
        Interlocked.Exchange(ref _barQueueDepth, barQueueDepth);
        if (lastTick.HasValue)
        {
            Interlocked.Exchange(
                ref _lastTickTicks,
                lastTick.Value.UtcTicks);
        }

        if (lastBar.HasValue)
        {
            Interlocked.Exchange(
                ref _lastBarTicks,
                lastBar.Value.UtcTicks);
        }
    }

    public void SetArchivedDay(DateOnly tradingDay) =>
        Interlocked.Exchange(
            ref _lastArchivedDayNumber,
            tradingDay.DayNumber);

    public long IncrementRejectedSnapshot() =>
        Interlocked.Increment(ref _rejectedSnapshots);

    public bool IsHealthy =>
        IsConnected &&
        Volatile.Read(ref _failure) is null &&
        Interlocked.Read(ref _dropped) == 0 &&
        Volatile.Read(ref _activeSubscriptions) >=
            Volatile.Read(ref _desiredSubscriptions);

    public bool HasFailure => Volatile.Read(ref _failure) is not null;

    public int ExpectedShardCount =>
        Volatile.Read(ref _expectedShardCount);

    public int ConnectedShardCount =>
        _shardStates.Values.Count(state =>
            state == SessionConnectionState.Connected);

    public void SetUniverse(
        int desiredSubscriptions,
        int activeSubscriptions,
        int receivingInstruments,
        int staleInstruments,
        int missingInstruments)
    {
        Volatile.Write(
            ref _desiredSubscriptions,
            desiredSubscriptions);
        Volatile.Write(
            ref _activeSubscriptions,
            activeSubscriptions);
        Volatile.Write(
            ref _receivingInstruments,
            receivingInstruments);
        Volatile.Write(
            ref _staleInstruments,
            staleInstruments);
        Volatile.Write(
            ref _missingInstruments,
            missingInstruments);
    }

    public async ValueTask WriteAsync(
        string path,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var payload = new
        {
            state = ((SessionConnectionState)Volatile.Read(ref _state)).ToString(),
            healthy = IsHealthy,
            checkpoint = Interlocked.Read(ref _checkpoint),
            written = Interlocked.Read(ref _written),
            dropped = Interlocked.Read(ref _dropped),
            activeInstruments = Volatile.Read(ref _activeInstruments),
            desiredSubscriptions = Volatile.Read(ref _desiredSubscriptions),
            activeSubscriptions = Volatile.Read(ref _activeSubscriptions),
            receivingInstruments = Volatile.Read(ref _receivingInstruments),
            staleInstruments = Volatile.Read(ref _staleInstruments),
            missingInstruments = Volatile.Read(ref _missingInstruments),
            rawQueueDepth = Volatile.Read(ref _rawQueueDepth),
            barQueueDepth = Volatile.Read(ref _barQueueDepth),
            reconnects = Interlocked.Read(ref _reconnects),
            rejectedSnapshots = Interlocked.Read(ref _rejectedSnapshots),
            connectionReason = Volatile.Read(ref _connectionReason),
            lastTickAt = ToDateTimeOffset(
                Interlocked.Read(ref _lastTickTicks)),
            lastBarAt = ToDateTimeOffset(
                Interlocked.Read(ref _lastBarTicks)),
            lastArchivedDay = ToDateOnly(
                Volatile.Read(ref _lastArchivedDayNumber)),
            failure = Volatile.Read(ref _failure)?.Message,
            updatedAt = DateTimeOffset.UtcNow
        };
        await using var stream = File.Create(path + ".tmp");
        await JsonSerializer.SerializeAsync(
            stream,
            payload,
            cancellationToken: cancellationToken);
        await stream.FlushAsync(cancellationToken);
        stream.Close();
        File.Move(path + ".tmp", path, true);
    }

    private static DateTimeOffset? ToDateTimeOffset(long ticks) =>
        ticks == DateTimeOffset.MinValue.Ticks
            ? null
            : new DateTimeOffset(ticks, TimeSpan.Zero);

    private static DateOnly? ToDateOnly(int dayNumber) =>
        dayNumber == 0 ? null : DateOnly.FromDayNumber(dayNumber);

    private bool IsConnected
    {
        get
        {
            var expected = Volatile.Read(ref _expectedShardCount);
            return expected > 0
                ? _shardStates.Count == expected &&
                  _shardStates.Values.All(state =>
                      state == SessionConnectionState.Connected)
                : (SessionConnectionState)Volatile.Read(ref _state) ==
                  SessionConnectionState.Connected;
        }
    }
}
