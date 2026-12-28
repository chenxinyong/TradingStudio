using CTP;
using TradingStudio.MarketData.Abstractions;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed class FtdcMdSession : IDisposable
{
    private static readonly TimeSpan DefaultLoginTimeout =
        TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultSubscriptionTimeout =
        TimeSpan.FromSeconds(15);

    private readonly CtpSettings _settings;
    private readonly FtdcMdAdapter _adapter;
    private readonly Channel<CtpTickSnapshot> _ticks;
    private readonly TimeSpan _loginTimeout;
    private readonly TimeSpan _subscriptionTimeout;
    private readonly TimeSpan _subscriptionBatchDelay;
    private readonly int _maxSubscriptionBatchSize;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _subscriptions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _unsubscriptions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly TaskCompletionSource<CtpLoginResult> _login =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _requestId;
    private int _connectStarted;
    private int _disposed;
    private long _received;
    private long _queued;
    private long _dropped;
    private int _peakQueueDepth;
    private long _lastDroppedTimeTicks = DateTimeOffset.MinValue.Ticks;
    private long _lastReceivedTimeTicks = DateTimeOffset.MinValue.Ticks;
    private readonly CtpSessionConnectionEvents? _events;

    public FtdcMdSession(
        CtpSettings settings,
        string flowPath,
        int queueCapacity = 100_000,
        CtpSessionConnectionEvents? events = null,
        TimeSpan? loginTimeout = null,
        TimeSpan? subscriptionTimeout = null,
        int subscriptionBatchSize = 100,
        TimeSpan? subscriptionBatchDelay = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _events = events;
        _settings.Validate();
        _loginTimeout = loginTimeout ?? DefaultLoginTimeout;
        _subscriptionTimeout = subscriptionTimeout ?? DefaultSubscriptionTimeout;
        _subscriptionBatchDelay = subscriptionBatchDelay ?? TimeSpan.Zero;
        if (subscriptionBatchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(subscriptionBatchSize));
        }

        if (_subscriptionBatchDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(subscriptionBatchDelay),
                "订阅批次间隔不能为负数。");
        }

        _maxSubscriptionBatchSize = subscriptionBatchSize;
        if (_loginTimeout <= TimeSpan.Zero || _subscriptionTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(loginTimeout),
                "连接超时时间必须大于 0。");
        }

        if (queueCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(queueCapacity),
                queueCapacity,
                "队列容量必须大于 0。");
        }

        _adapter = new FtdcMdAdapter(flowPath, false, false);
        _ticks = Channel.CreateBounded<CtpTickSnapshot>(new BoundedChannelOptions(queueCapacity)
        {
            SingleReader = false,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        _adapter.OnFrontEvent += OnFrontEvent;
        _adapter.OnRspEvent += OnResponse;
        _adapter.OnRtnEvent += OnReturn;
    }

    public async ValueTask<CtpLoginResult> ConnectAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        if (Interlocked.Exchange(ref _connectStarted, 1) != 0)
        {
            throw new InvalidOperationException("MD 会话已经启动。");
        }

        _adapter.RegisterFront(_settings.MarketDataFrontAddress);
        _events?.StateChanged?.Invoke(new(
            SessionConnectionState.Connecting,
            DateTimeOffset.UtcNow));
        _adapter.Init();
        using var timeout = new CancellationTokenSource(_loginTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeout.Token);
        try
        {
            return await _login.Task.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested)
        {
            var exception = new TimeoutException(
                $"MD 登录超时（{_loginTimeout}）。");
            _login.TrySetException(exception);
            throw exception;
        }
    }

    public async ValueTask<CtpTickSnapshot> SubscribeAsync(
        string instrumentId,
        CancellationToken cancellationToken)
    {
        await SubscribeForAcknowledgmentAsync(instrumentId, cancellationToken);
        return await ReadMatchingTickAsync(instrumentId, cancellationToken);
    }

    public ValueTask SubscribeForAcknowledgmentAsync(
        string instrumentId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        return SubscribeForAcknowledgmentAsync(
            [instrumentId],
            cancellationToken);
    }

    public async ValueTask SubscribeForAcknowledgmentAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken)
    {
        var failed = await SubscribeForAcknowledgmentWithResultAsync(
            instrumentIds,
            cancellationToken);
        if (failed.Count > 0)
        {
            throw new TimeoutException(
                $"行情订阅失败或超时（{_subscriptionTimeout}，" +
                $"{failed.Count} 个合约）。");
        }
    }

    /// <summary>
    /// 批量订阅并返回未确认的合约。单个批次超时只影响该批次，
    /// 已确认的批次和会话保持可用。
    /// </summary>
    public async ValueTask<IReadOnlyList<string>> SubscribeForAcknowledgmentWithResultAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instrumentIds);
        if (!_login.Task.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException("MD 会话尚未登录，无法订阅。");
        }

        var ids = instrumentIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var requested = new List<string>(ids.Length);
        foreach (var instrumentId in ids)
        {
            var subscribed = _subscriptions.GetOrAdd(
                instrumentId,
                _ => new TaskCompletionSource<string>(
                    TaskCreationOptions.RunContinuationsAsynchronously));
            if (subscribed.Task.IsCompletedSuccessfully)
            {
                continue;
            }

            requested.Add(instrumentId);
        }

        if (requested.Count == 0)
        {
            return Array.Empty<string>();
        }

        var failed = await SubscriptionBatchExecutor.ExecuteWithResultAsync(
            requested.Chunk(_maxSubscriptionBatchSize),
            async (batch, token) =>
            {
                var completions = batch
                    .Select(instrumentId => _subscriptions[instrumentId])
                    .ToArray();
                var result = _adapter.SubscribeMarketData(batch);
                if (result != 0)
                {
                    foreach (var instrumentId in batch)
                    {
                        _subscriptions.TryRemove(instrumentId, out _);
                    }

                    throw new InvalidOperationException(
                        $"行情订阅请求返回错误码 {result}" +
                        $"（{batch.Length} 个合约）。");
                }

                await Task.WhenAll(
                    completions.Select(completion => completion.Task))
                    .WaitAsync(token);
            },
            _subscriptionTimeout,
            cancellationToken,
            _subscriptionBatchDelay);

        if (failed.Count > 0)
        {
            var exception = new TimeoutException(
                $"行情订阅失败或超时（{_subscriptionTimeout}，" +
                $"{failed.Count} 个合约）。");
            foreach (var instrumentId in failed)
            {
                if (_subscriptions.TryRemove(instrumentId, out var completion))
                {
                    completion.TrySetException(exception);
                }
            }
        }

        return failed;
    }

    public ValueTask UnsubscribeForAcknowledgmentAsync(
        string instrumentId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        return UnsubscribeForAcknowledgmentAsync(
            [instrumentId],
            cancellationToken);
    }

    public async ValueTask UnsubscribeForAcknowledgmentAsync(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instrumentIds);
        if (!_login.Task.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException("MD 会话尚未登录，无法退订。");
        }

        var ids = instrumentIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Where(id => _subscriptions.ContainsKey(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(_subscriptionTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeout.Token);
        try
        {
            foreach (var batch in ids.Chunk(_maxSubscriptionBatchSize))
            {
                var completions = batch
                    .Select(instrumentId => _unsubscriptions.GetOrAdd(
                        instrumentId,
                        _ => new TaskCompletionSource<string>(
                            TaskCreationOptions.RunContinuationsAsynchronously)))
                    .ToArray();
                var result = _adapter.UnSubscribeMarketData(batch);
                if (result != 0)
                {
                    foreach (var instrumentId in batch)
                    {
                        _unsubscriptions.TryRemove(instrumentId, out _);
                    }

                    throw new InvalidOperationException(
                        $"行情退订请求返回错误码 {result}" +
                        $"（{batch.Length} 个合约）。");
                }

                await Task.WhenAll(
                    completions.Select(completion => completion.Task))
                    .WaitAsync(linked.Token);
            }
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested)
        {
            var exception = new TimeoutException(
                $"行情退订超时（{_subscriptionTimeout}，" +
                $"{ids.Length} 个合约）。");
            foreach (var instrumentId in ids)
            {
                if (_unsubscriptions.TryRemove(
                    instrumentId,
                    out var completion))
                {
                    completion.TrySetException(exception);
                }
            }

            throw exception;
        }
    }

    public IAsyncEnumerable<CtpTickSnapshot> ReadAsync(
        CancellationToken cancellationToken) =>
        _ticks.Reader.ReadAllAsync(cancellationToken);

    public CtpMdMetrics GetMetrics(long normalized = 0, long rejected = 0)
    {
        var lastTicks = Interlocked.Read(ref _lastReceivedTimeTicks);
        var lastDroppedTicks = Interlocked.Read(ref _lastDroppedTimeTicks);
        return new CtpMdMetrics(
            Interlocked.Read(ref _received),
            Interlocked.Read(ref _queued),
            Interlocked.Read(ref _dropped),
            normalized,
            rejected,
            _ticks.Reader.Count,
            lastTicks == DateTimeOffset.MinValue.Ticks
                ? null
                : new DateTimeOffset(lastTicks, TimeSpan.Zero))
        {
            PeakQueueDepth = Volatile.Read(ref _peakQueueDepth),
            LastDroppedTime = lastDroppedTicks == DateTimeOffset.MinValue.Ticks
                ? null
                : new DateTimeOffset(lastDroppedTicks, TimeSpan.Zero)
        };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _adapter.OnFrontEvent -= OnFrontEvent;
        _adapter.OnRspEvent -= OnResponse;
        _adapter.OnRtnEvent -= OnReturn;
        _adapter.Dispose();
        _ticks.Writer.TryComplete();
    }

    private async ValueTask<CtpTickSnapshot> ReadMatchingTickAsync(
        string instrumentId,
        CancellationToken cancellationToken)
    {
        await foreach (var tick in _ticks.Reader.ReadAllAsync(cancellationToken))
        {
            if (string.Equals(
                tick.InstrumentId,
                instrumentId,
                StringComparison.OrdinalIgnoreCase))
            {
                return tick;
            }
        }

        throw new InvalidOperationException("行情 tick 流已结束。");
    }

    private void OnFrontEvent(object? sender, OnFrontEventArgs arguments)
    {
        try
        {
            HandleFrontEvent(arguments);
        }
        catch (Exception exception)
        {
            _login.TrySetException(exception);
        }
    }

    private void HandleFrontEvent(OnFrontEventArgs arguments)
    {
        if (arguments.EventType == EnumOnFrontType.OnFrontConnected)
        {
            var result = _adapter.ReqUserLogin(new ThostFtdcReqUserLoginField
            {
                BrokerID = _settings.BrokerId,
                UserID = _settings.UserId,
                Password = _settings.Password
            }, NextRequestId());
            if (result != 0)
            {
                _login.TrySetException(new InvalidOperationException(
                    $"MD 登录请求返回错误码 {result}。"));
            }
        }
        else if (arguments.EventType == EnumOnFrontType.OnFrontDisconnected)
        {
            var exception = new IOException(
                $"CTP 行情前置已断开：原因={arguments.Reason}。");
            _login.TrySetException(exception);
            foreach (var subscription in _subscriptions)
            {
                _events?.VolumeBaselineReset?.Invoke(subscription.Key);
                subscription.Value.TrySetException(exception);
            }

            foreach (var unsubscription in _unsubscriptions)
            {
                unsubscription.Value.TrySetException(exception);
            }

            _subscriptions.Clear();
            _unsubscriptions.Clear();
            _events?.StateChanged?.Invoke(new(
                SessionConnectionState.Disconnected,
                DateTimeOffset.UtcNow,
                $"reason={arguments.Reason}"));
        }
    }

    private void OnResponse(object? sender, OnRspEventArgs arguments)
    {
        try
        {
            HandleResponse(arguments);
        }
        catch (Exception exception)
        {
            _login.TrySetException(exception);
        }
    }

    private void HandleResponse(OnRspEventArgs arguments)
    {
        if (arguments.EventType == EnumOnRspType.OnRspSubMarketData)
        {
            if (arguments.Param == IntPtr.Zero)
            {
                if (!arguments.RspInfo.IsSuccess())
                {
                    var failure = new InvalidOperationException(
                        "行情订阅失败：" +
                        arguments.RspInfo.GetMessage());
                    foreach (var pending in _subscriptions)
                    {
                        pending.Value.TrySetException(failure);
                    }

                    _subscriptions.Clear();
                }

                return;
            }

            var instrumentId =
                Conv.P2S<ThostFtdcSpecificInstrumentField>(arguments.Param).InstrumentID;
            if (!_subscriptions.TryGetValue(instrumentId, out var completion))
            {
                return;
            }

            if (arguments.RspInfo.IsSuccess())
            {
                completion.TrySetResult(instrumentId);
            }
            else
            {
                completion.TrySetException(new InvalidOperationException(
                    $"行情订阅 {instrumentId} 失败：" +
                    arguments.RspInfo.GetMessage()));
            }

            return;
        }

        if (arguments.EventType == EnumOnRspType.OnRspUnSubMarketData)
        {
            if (arguments.Param == IntPtr.Zero)
            {
                if (!arguments.RspInfo.IsSuccess())
                {
                    var failure = new InvalidOperationException(
                        "行情退订失败：" +
                        arguments.RspInfo.GetMessage());
                    foreach (var pending in _unsubscriptions)
                    {
                        pending.Value.TrySetException(failure);
                    }

                    _unsubscriptions.Clear();
                }

                return;
            }

            var instrumentId =
                Conv.P2S<ThostFtdcSpecificInstrumentField>(
                    arguments.Param).InstrumentID;
            if (!_unsubscriptions.TryRemove(
                instrumentId,
                out var completion))
            {
                return;
            }

            if (arguments.RspInfo.IsSuccess())
            {
                _subscriptions.TryRemove(instrumentId, out _);
                completion.TrySetResult(instrumentId);
            }
            else
            {
                completion.TrySetException(new InvalidOperationException(
                    $"行情退订 {instrumentId} 失败：" +
                    arguments.RspInfo.GetMessage()));
            }

            return;
        }

        if (arguments.EventType != EnumOnRspType.OnRspUserLogin)
        {
            return;
        }

        if (!arguments.RspInfo.IsSuccess())
        {
            _login.TrySetException(new InvalidOperationException(
                $"MD 登录失败：{arguments.RspInfo.GetMessage()}"));
            return;
        }

        var login = arguments.Param == IntPtr.Zero
            ? null
            : Conv.P2S<ThostFtdcRspUserLoginField>(arguments.Param);
        _login.TrySetResult(new CtpLoginResult(
            login?.TradingDay ?? _adapter.GetTradingDay(),
            login?.FrontID ?? 0,
            login?.SessionID ?? 0,
            login?.MaxOrderRef,
            false));
        _events?.StateChanged?.Invoke(new(
            SessionConnectionState.Connected,
            DateTimeOffset.UtcNow));
    }

    private void OnReturn(object? sender, OnRtnEventArgs arguments)
    {
        try
        {
            HandleReturn(arguments);
        }
        catch (Exception exception)
        {
            _ticks.Writer.TryComplete(exception);
        }
    }

    private void HandleReturn(OnRtnEventArgs arguments)
    {
        if (arguments.EventType != EnumOnRtnType.OnRtnDepthMarketData ||
            arguments.Param == IntPtr.Zero)
        {
            return;
        }

        var tick = Conv.P2S<ThostFtdcDepthMarketDataField>(arguments.Param);
        var receivedTime = DateTimeOffset.UtcNow;
        var snapshot = new CtpTickSnapshot(
            tick.InstrumentID,
            tick.ExchangeID,
            tick.ActionDay,
            tick.TradingDay,
            receivedTime,
            tick.LastPrice,
            tick.Volume,
            tick.Turnover,
            tick.BidPrice1,
            tick.BidVolume1,
            tick.AskPrice1,
            tick.AskVolume1,
            tick.OpenInterest,
            tick.PreSettlementPrice,
            tick.UpperLimitPrice,
            tick.LowerLimitPrice,
            tick.UpdateTime,
            tick.UpdateMillisec,
            tick.BidPrice2,
            tick.BidVolume2,
            tick.BidPrice3,
            tick.BidVolume3,
            tick.BidPrice4,
            tick.BidVolume4,
            tick.BidPrice5,
            tick.BidVolume5,
            tick.AskPrice2,
            tick.AskVolume2,
            tick.AskPrice3,
            tick.AskVolume3,
            tick.AskPrice4,
            tick.AskVolume4,
            tick.AskPrice5,
            tick.AskVolume5);
        if (_subscriptions.TryGetValue(snapshot.InstrumentId, out var subscription))
        {
            subscription.TrySetResult(snapshot.InstrumentId);
        }

        Interlocked.Increment(ref _received);
        Interlocked.Exchange(ref _lastReceivedTimeTicks, receivedTime.Ticks);
        if (_ticks.Writer.TryWrite(snapshot))
        {
            Interlocked.Increment(ref _queued);
            UpdatePeakQueueDepth(_ticks.Reader.Count);
        }
        else
        {
            Interlocked.Increment(ref _dropped);
            Interlocked.Exchange(ref _lastDroppedTimeTicks, receivedTime.Ticks);
        }
    }

    private void UpdatePeakQueueDepth(int depth)
    {
        var current = Volatile.Read(ref _peakQueueDepth);
        while (depth > current)
        {
            var observed = Interlocked.CompareExchange(
                ref _peakQueueDepth,
                depth,
                current);
            if (observed == current)
            {
                return;
            }

            current = observed;
        }
    }

    private int NextRequestId() => Interlocked.Increment(ref _requestId);
}
