using System.Collections.Concurrent;
using System.Text.Json;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Worker;

public sealed class WorkerHealth
{
    private static readonly long BarIntervalTicks =
        TimeSpan.FromMinutes(1).Ticks;

    private int _state = (int)SessionConnectionState.Stopped;
    private Exception? _failure;
    private long _checkpoint;
    private long _written;
    private long _dropped;
    private int _activeInstruments;
    private int _rawQueueDepth;
    private int _barQueueDepth;
    private long _lastTickTicks = DateTimeOffset.MinValue.Ticks;
    private long _lastReceiveTicks = DateTimeOffset.MinValue.Ticks;
    private long _lastBarTicks = DateTimeOffset.MinValue.Ticks;
    private long _reconnects;
    private long _rejectedSnapshots;
    private long _ctpDropped;
    private long _ctpQueueDepth;
    private long _ctpQueuePeak;
    private int _rawQueuePeak;
    private int _barQueuePeak;
    private long _hubDropped;
    private long _routerErrors;
    private long _rawLastCommitTicks;
    private long _barLastCommitTicks;
    private string _archiveState = "Idle";
    private string? _archiveLastError;
    private int _lastArchivedDayNumber;
    private string? _connectionReason;
    private readonly ConcurrentDictionary<int, SessionConnectionState> _shardStates = new();
    private int _expectedShardCount;
    private int _desiredSubscriptions;
    private int _activeSubscriptions;
    private int _receivingInstruments;
    private int _staleInstruments;
    private int _missingInstruments;
    private int _inSession;
    private long _inSessionSinceTicks;
    private long _staleThresholdTicks =
        TimeSpan.FromSeconds(60).Ticks;
    private long _barStaleThresholdTicks =
        TimeSpan.FromSeconds(120).Ticks;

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

    public void SetArchiveStatus(string state, string? error = null)
    {
        Volatile.Write(ref _archiveState, state);
        Volatile.Write(ref _archiveLastError, error);
    }

    public void SetObservability(
        long ctpDropped,
        long ctpQueueDepth,
        long ctpQueuePeak,
        int rawQueuePeak,
        int barQueuePeak,
        long hubDropped,
        long routerErrors,
        DateTimeOffset? rawLastCommitAt = null,
        DateTimeOffset? barLastCommitAt = null)
    {
        Interlocked.Exchange(ref _ctpDropped, ctpDropped);
        Interlocked.Exchange(ref _ctpQueueDepth, ctpQueueDepth);
        Interlocked.Exchange(ref _ctpQueuePeak, ctpQueuePeak);
        Interlocked.Exchange(ref _rawQueuePeak, rawQueuePeak);
        Interlocked.Exchange(ref _barQueuePeak, barQueuePeak);
        Interlocked.Exchange(ref _hubDropped, hubDropped);
        Interlocked.Exchange(ref _routerErrors, routerErrors);
        Interlocked.Exchange(
            ref _rawLastCommitTicks,
            rawLastCommitAt?.UtcTicks ?? 0);
        Interlocked.Exchange(
            ref _barLastCommitTicks,
            barLastCommitAt?.UtcTicks ?? 0);
    }

    public void SetPipeline(
        int activeInstruments,
        int rawQueueDepth,
        int barQueueDepth,
        DateTimeOffset? lastTick,
        DateTimeOffset? lastBar,
        DateTimeOffset? lastReceive = null)
    {
        Interlocked.Exchange(ref _activeInstruments, activeInstruments);
        Interlocked.Exchange(ref _rawQueueDepth, rawQueueDepth);
        Interlocked.Exchange(ref _barQueueDepth, barQueueDepth);
        if (lastTick.HasValue)
        {
            var ticks = lastTick.Value.UtcTicks;
            MonotonicTimestamp.UpdateMax(ref _lastTickTicks, ticks);
            MonotonicTimestamp.UpdateMax(ref _lastReceiveTicks, ticks);
        }

        if (lastReceive.HasValue)
        {
            MonotonicTimestamp.UpdateMax(
                ref _lastReceiveTicks,
                lastReceive.Value.UtcTicks);
        }

        if (lastBar.HasValue)
        {
            MonotonicTimestamp.UpdateMax(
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
        Interlocked.Read(ref _ctpDropped) == 0 &&
        Volatile.Read(ref _activeSubscriptions) >=
            Volatile.Read(ref _desiredSubscriptions) &&
        (Volatile.Read(ref _inSession) == 0 ||
            (IsFreshTick && IsFreshBar));

    public void SetInSession(bool inSession, DateTimeOffset? at = null)
    {
        if (inSession)
        {
            if (Interlocked.Exchange(ref _inSession, 1) == 0)
            {
                Interlocked.Exchange(
                    ref _inSessionSinceTicks,
                    (at ?? DateTimeOffset.UtcNow).UtcTicks);
            }

            return;
        }

        Volatile.Write(ref _inSession, 0);
        Interlocked.Exchange(ref _inSessionSinceTicks, 0);
    }

    public void SetFreshnessPolicy(TimeSpan staleThreshold)
    {
        if (staleThreshold < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(staleThreshold));
        }

        Interlocked.Exchange(
            ref _staleThresholdTicks,
            staleThreshold.Ticks);
    }

    public void SetBarFreshnessPolicy(TimeSpan staleThreshold)
    {
        if (staleThreshold < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(staleThreshold));
        }

        Interlocked.Exchange(
            ref _barStaleThresholdTicks,
            staleThreshold.Ticks);
    }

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
        var lastTickTicks = Interlocked.Read(ref _lastTickTicks);
        var lastReceiveTicks = Interlocked.Read(ref _lastReceiveTicks);
        var lastBarTicks = Interlocked.Read(ref _lastBarTicks);
        var inSession = Volatile.Read(ref _inSession) != 0;
        var degradedReasons = new List<string>();
        if (!IsConnected)
        {
            degradedReasons.Add("disconnected");
        }

        if (Volatile.Read(ref _failure) is not null)
        {
            degradedReasons.Add("failure");
        }

        if (Interlocked.Read(ref _dropped) != 0)
        {
            degradedReasons.Add("dropped");
        }

        if (Interlocked.Read(ref _ctpDropped) != 0)
        {
            degradedReasons.Add("ctpDropped");
        }

        if (Volatile.Read(ref _activeSubscriptions) <
            Volatile.Read(ref _desiredSubscriptions))
        {
            degradedReasons.Add("subscriptions");
        }

        if (inSession && !IsFreshTick)
        {
            degradedReasons.Add("staleTick");
        }

        if (inSession && !IsFreshBar)
        {
            degradedReasons.Add("staleBar");
        }

        if (string.Equals(
            Volatile.Read(ref _archiveState),
            "Failed",
            StringComparison.Ordinal))
        {
            degradedReasons.Add("archiveFailed");
        }

        var payload = new
        {
            state = ((SessionConnectionState)Volatile.Read(ref _state)).ToString(),
            healthy = IsHealthy,
            inSession,
            degradedReasons,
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
            ctpDropped = Interlocked.Read(ref _ctpDropped),
            ctpQueueDepth = Interlocked.Read(ref _ctpQueueDepth),
            ctpQueuePeak = Interlocked.Read(ref _ctpQueuePeak),
            rawQueuePeak = Volatile.Read(ref _rawQueuePeak),
            barQueuePeak = Volatile.Read(ref _barQueuePeak),
            hubDropped = Interlocked.Read(ref _hubDropped),
            routerErrors = Interlocked.Read(ref _routerErrors),
            rawLastCommitAt = ToDateTimeOffset(
                Interlocked.Read(ref _rawLastCommitTicks)),
            barLastCommitAt = ToDateTimeOffset(
                Interlocked.Read(ref _barLastCommitTicks)),
            archiveState = Volatile.Read(ref _archiveState),
            archiveLastError = Volatile.Read(ref _archiveLastError),
            connectionReason = Volatile.Read(ref _connectionReason),
            lastTickAt = ToDateTimeOffset(lastTickTicks),
            lastTickAgeSeconds = lastTickTicks == DateTimeOffset.MinValue.Ticks
                ? (double?)null
                : Math.Round(
                    (DateTimeOffset.UtcNow -
                        new DateTimeOffset(lastTickTicks, TimeSpan.Zero))
                    .TotalSeconds,
                    3),
            lastReceiveAt = ToDateTimeOffset(lastReceiveTicks),
            lastReceiveAgeSeconds =
                lastReceiveTicks == DateTimeOffset.MinValue.Ticks
                    ? (double?)null
                    : Math.Round(
                        (DateTimeOffset.UtcNow -
                            new DateTimeOffset(
                                lastReceiveTicks,
                                TimeSpan.Zero))
                        .TotalSeconds,
                        3),
            lastBarAt = ToDateTimeOffset(lastBarTicks),
            lastBarAgeSeconds = lastBarTicks == DateTimeOffset.MinValue.Ticks
                ? (double?)null
                : Math.Round(
                    (DateTimeOffset.UtcNow -
                        new DateTimeOffset(lastBarTicks, TimeSpan.Zero))
                    .TotalSeconds,
                    3),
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
        ticks <= 0
            ? null
            : new DateTimeOffset(ticks, TimeSpan.Zero);

    private static DateOnly? ToDateOnly(int dayNumber) =>
        dayNumber == 0 ? null : DateOnly.FromDayNumber(dayNumber);

    private bool IsFreshTick
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastReceiveTicks);
            if (ticks == DateTimeOffset.MinValue.Ticks)
            {
                ticks = Interlocked.Read(ref _lastTickTicks);
            }

            if (ticks == DateTimeOffset.MinValue.Ticks)
            {
                return false;
            }

            var age = DateTimeOffset.UtcNow -
                new DateTimeOffset(ticks, TimeSpan.Zero);
            return age <= TimeSpan.FromTicks(
                Interlocked.Read(ref _staleThresholdTicks));
        }
    }

    private bool IsFreshBar
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            var threshold = TimeSpan.FromTicks(
                Interlocked.Read(ref _barStaleThresholdTicks));
            var ticks = Interlocked.Read(ref _lastBarTicks);
            var sessionSince = Interlocked.Read(ref _inSessionSinceTicks);
            if (ticks == DateTimeOffset.MinValue.Ticks ||
                (sessionSince > 0 && ticks < sessionSince))
            {
                // 新交易时段尚未写出第一根 bar 时，给一个宽限窗口。
                return sessionSince > 0 &&
                    now - new DateTimeOffset(sessionSince, TimeSpan.Zero) <=
                    threshold;
            }

            // _lastBarTicks 记录的是分钟线的开始时间；该分钟线覆盖
            // [Start, Start + 1min)，因此新鲜度从结束时间开始计算，
            // 避免整分钟边界上恰好达到阈值造成瞬时 staleBar。
            var barEndTicks = ticks + BarIntervalTicks;
            return now - new DateTimeOffset(barEndTicks, TimeSpan.Zero) <=
                threshold;
        }
    }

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
