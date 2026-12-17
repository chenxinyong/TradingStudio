using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Core;

public sealed class ReconnectController : IAsyncDisposable
{
    private readonly Func<IMarketDataSession> _sessionFactory;
    private readonly ExponentialBackoff _backoff;
    private readonly HashSet<string> _subscriptions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _activeSubscriptions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _subscriptionLock = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly Action<ConnectionStateChanged>? _stateChanged;
    private readonly Action<MarketDataEnvelope>? _marketEvent;
    private readonly TimeSpan _stableResetAfter;
    private IMarketDataSession? _session;
    private CancellationTokenSource? _stop;
    private Task? _run;
    private bool _connected;

    public ReconnectController(
        Func<IMarketDataSession> sessionFactory,
        ExponentialBackoff backoff,
        Action<ConnectionStateChanged>? stateChanged = null,
        Action<MarketDataEnvelope>? marketEvent = null,
        TimeSpan? stableResetAfter = null)
    {
        _sessionFactory = sessionFactory ??
            throw new ArgumentNullException(nameof(sessionFactory));
        _backoff = backoff ?? throw new ArgumentNullException(nameof(backoff));
        _stateChanged = stateChanged;
        _marketEvent = marketEvent;
        _stableResetAfter = stableResetAfter ?? TimeSpan.FromSeconds(60);
        if (_stableResetAfter <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stableResetAfter),
                "稳定重置时间必须大于 0。");
        }
    }

    public void AddSubscription(string instrumentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        lock (_subscriptionLock)
        {
            _subscriptions.Add(instrumentId);
        }
    }

    public void RemoveSubscription(string instrumentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        lock (_subscriptionLock)
        {
            _subscriptions.Remove(instrumentId);
        }
    }

    public IReadOnlyCollection<string> GetSubscriptions()
    {
        lock (_subscriptionLock)
        {
            return _subscriptions.ToArray();
        }
    }

    public int ActiveSubscriptionCount
    {
        get
        {
            lock (_subscriptionLock)
            {
                return _activeSubscriptions.Count;
            }
        }
    }

    /// <summary>
    /// 用完整期望集合替换当前订阅，并对已连接会话执行增量增删。
    /// 未连接时只更新期望集合，重连时会自动全量恢复。
    /// </summary>
    public async ValueTask ApplySubscriptionsAsync(
        IReadOnlyCollection<string> desired,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(desired);
        var desiredSet = new HashSet<string>(
            desired,
            StringComparer.OrdinalIgnoreCase);
        lock (_subscriptionLock)
        {
            _subscriptions.Clear();
            _subscriptions.UnionWith(desiredSet);
        }

        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            if (!_connected || _session is null)
            {
                return;
            }

            string[] add;
            string[] remove;
            lock (_subscriptionLock)
            {
                add = _subscriptions
                    .Except(_activeSubscriptions, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                remove = _activeSubscriptions
                    .Except(_subscriptions, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            var failed = add.Length > 0
                ? await SubscribeWithRetryAsync(_session, add, cancellationToken)
                : Array.Empty<string>();

            if (remove.Length > 0)
            {
                await _session.UnsubscribeManyAsync(
                    remove,
                    cancellationToken);
            }

            var failedSet = new HashSet<string>(
                failed,
                StringComparer.OrdinalIgnoreCase);
            lock (_subscriptionLock)
            {
                foreach (var instrumentId in remove)
                {
                    _activeSubscriptions.Remove(instrumentId);
                }

                foreach (var instrumentId in add)
                {
                    if (!failedSet.Contains(instrumentId))
                    {
                        _activeSubscriptions.Add(instrumentId);
                    }
                }
            }
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_run is not null)
        {
            throw new InvalidOperationException("重连控制器已经启动。");
        }

        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _run = RunAsync(_stop.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (_stop is null || _run is null)
        {
            return;
        }

        await _stop.CancelAsync();
        try
        {
            await _run;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        finally
        {
            _stateChanged?.Invoke(new(
                SessionConnectionState.Stopped,
                DateTimeOffset.UtcNow));
        }
    }

    public IAsyncDisposable? ActiveSession => _session;

    public async ValueTask DisposeAsync() => await StopAsync();

    private static async ValueTask<IReadOnlyList<string>> SubscribeWithRetryAsync(
        IMarketDataSession session,
        IReadOnlyCollection<string> desired,
        CancellationToken cancellationToken)
    {
        if (desired.Count == 0)
        {
            return Array.Empty<string>();
        }

        IReadOnlyCollection<string> pending = desired;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(
                    TimeSpan.FromMilliseconds(500),
                    cancellationToken);
            }

            var failed = await session.SubscribeManyWithResultAsync(
                pending,
                cancellationToken);
            if (failed.Count == 0)
            {
                return Array.Empty<string>();
            }

            pending = failed;
        }

        return pending.ToArray();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var attempt = 0;
        var hasConnected = false;
        var connectedAt = DateTimeOffset.MinValue;
        while (!cancellationToken.IsCancellationRequested)
        {
            attempt++;
            _stateChanged?.Invoke(new(
                hasConnected || attempt > 1
                    ? SessionConnectionState.Reconnecting
                    : SessionConnectionState.Connecting,
                DateTimeOffset.UtcNow,
                Attempt: attempt));
            try
            {
                await _sessionGate.WaitAsync(cancellationToken);
                try
                {
                    _session = _sessionFactory();
                    await _session.ConnectAsync(cancellationToken);
                    string[] desired;
                    lock (_subscriptionLock)
                    {
                        desired = _subscriptions.ToArray();
                    }

                    var failed = await SubscribeWithRetryAsync(
                        _session,
                        desired,
                        cancellationToken);
                    var failedSet = new HashSet<string>(
                        failed,
                        StringComparer.OrdinalIgnoreCase);
                    lock (_subscriptionLock)
                    {
                        _activeSubscriptions.Clear();
                        _activeSubscriptions.UnionWith(
                            desired.Where(instrumentId =>
                                !failedSet.Contains(instrumentId)));
                    }

                    _connected = true;
                    connectedAt = DateTimeOffset.UtcNow;
                }
                finally
                {
                    _sessionGate.Release();
                }

                hasConnected = true;
                _stateChanged?.Invoke(new(
                    SessionConnectionState.Connected,
                    DateTimeOffset.UtcNow,
                    Attempt: 1));
                await foreach (var marketEvent in _session.ReadAsync(cancellationToken))
                {
                    _marketEvent?.Invoke(marketEvent);
                }

                throw new InvalidOperationException(
                    "行情会话意外结束。");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                var disconnectedAt = DateTimeOffset.UtcNow;
                var stableFor = connectedAt == DateTimeOffset.MinValue
                    ? TimeSpan.Zero
                    : disconnectedAt - connectedAt;
                if (stableFor >= _stableResetAfter)
                {
                    // 只有稳定运行一段时间后才重置退避；
                    // 否则前置抖动会导致 1 秒重连风暴。
                    attempt = 0;
                }

                var failedAttempt = Math.Max(1, attempt);
                _stateChanged?.Invoke(new(
                    SessionConnectionState.Disconnected,
                    disconnectedAt,
                    exception.Message,
                    failedAttempt));
            }
            finally
            {
                connectedAt = DateTimeOffset.MinValue;
                await _sessionGate.WaitAsync(CancellationToken.None);
                try
                {
                    _connected = false;
                    lock (_subscriptionLock)
                    {
                        _activeSubscriptions.Clear();
                    }

                    if (_session is not null)
                    {
                        await _session.DisposeAsync();
                        _session = null;
                    }
                }
                finally
                {
                    _sessionGate.Release();
                }
            }

            try
            {
                await Task.Delay(
                    _backoff.GetDelay(Math.Max(1, attempt)),
                    cancellationToken);
            }
            catch (OperationCanceledException) when (
                cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
