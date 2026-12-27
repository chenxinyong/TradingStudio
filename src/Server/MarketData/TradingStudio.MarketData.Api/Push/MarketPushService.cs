using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.Channels;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Consumer;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace TradingStudio.MarketData.Api.Push;

/// <summary>
/// 进程内行情推送服务：只订阅一次 IMarketDataConsumer，按合约合并快照，
/// 再向每个 SignalR 会话输出批量帧。
/// </summary>
public sealed class MarketPushService : BackgroundService
{
    private static readonly Meter PushMeter = new("MarketData", "1.0.0");
    // OTel 名称使用点号；Prometheus exporter 会转换为下划线并追加 _total。
    private static readonly Counter<long> PushTicks =
        PushMeter.CreateCounter<long>("marketdata.push.ticks");
    private static readonly Counter<long> PushBatches =
        PushMeter.CreateCounter<long>("marketdata.push.batches");
    private static readonly Counter<long> PushDropped =
        PushMeter.CreateCounter<long>("marketdata.push.dropped");
    private static readonly UpDownCounter<long> Connections =
        PushMeter.CreateUpDownCounter<long>("marketdata.push.connections");

    private readonly IMarketDataConsumer _consumer;
    private readonly MarketPushOptions _options;
    private readonly ILogger<MarketPushService> _logger;
    private readonly object _gate = new();
    private readonly Dictionary<int, InstrumentState> _instruments = [];
    private readonly Dictionary<Guid, MarketPushSession> _sessions = [];
    private long _batchSequence;
    private bool _sourceCompleted;

    public MarketPushService(
        IMarketDataConsumer consumer,
        IOptions<MarketPushOptions> options,
        ILogger<MarketPushService> logger)
    {
        _consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IReadOnlyList<MarketTickDto> GetLatest(
        IReadOnlyCollection<int>? instrumentIds = null)
    {
        lock (_gate)
        {
            var filter = instrumentIds is { Count: > 0 }
                ? new HashSet<int>(instrumentIds)
                : null;
            return _instruments.Values
                .Where(state =>
                    state.Latest is not null &&
                    (filter is null || filter.Contains(state.InstrumentId)))
                .OrderBy(state => state.InstrumentId)
                .Select(state => state.Latest!)
                .ToArray();
        }
    }

    public MarketPushStream Subscribe(
        MarketSubscription subscription,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var session = CreateSession(subscription, cancellationToken);

        lock (_gate)
        {
            var snapshot = BuildSnapshotLocked(session);
            if (!session.TryEnqueue(CreateBatch(snapshot, isSnapshot: true)))
            {
                throw new InvalidOperationException("推送队列已满，无法发送快照。");
            }

            _sessions.Add(session.Id, session);
            Connections.Add(1);
            if (_sourceCompleted)
            {
                session.Complete();
            }
        }

        _logger.LogInformation(
            "SignalR 行情订阅：合约数={Count}，kind={Kind}，mode={Mode}。",
            session.Instruments?.Count ?? 0,
            subscription.Kind,
            subscription.Mode);
        return new MarketPushStream(this, session);
    }

    internal void Unsubscribe(MarketPushSession session)
    {
        lock (_gate)
        {
            if (_sessions.Remove(session.Id))
            {
                session.Complete();
                Connections.Add(-1);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var flushCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var flushTask = FlushLoopAsync(flushCts.Token);
        try
        {
            await foreach (var marketEvent in _consumer.StreamAsync(
                instrument: null,
                kind: null,
                stoppingToken))
            {
                Process(marketEvent);
            }

            _logger.LogInformation("行情推送源已结束。");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "行情推送源异常，现有客户端将断开。");
        }
        finally
        {
            flushCts.Cancel();
            try
            {
                await flushTask;
            }
            catch (OperationCanceledException)
            {
            }

            lock (_gate)
            {
                FlushAllLocked(force: true);
                _sourceCompleted = true;
                foreach (var session in _sessions.Values)
                {
                    session.Complete();
                }

                if (_sessions.Count > 0)
                {
                    Connections.Add(-_sessions.Count);
                }

                _sessions.Clear();
            }
        }
    }

    private async Task FlushLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(
            TimeSpan.FromMilliseconds(_options.FlushTickMilliseconds));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            lock (_gate)
            {
                FlushAllLocked(force: false);
            }
        }
    }

    private void Process(in MarketDataEnvelope marketEvent)
    {
        var header = marketEvent.Header;
        lock (_gate)
        {
            if (!_instruments.TryGetValue(header.Instrument.Value, out var state))
            {
                state = new InstrumentState(header.Instrument.Value);
                _instruments.Add(state.InstrumentId, state);
            }

            var pending = state.Pending;
            if (pending is null || pending.SourceSequence != header.Sequence)
            {
                if (pending is not null)
                {
                    FinalizeLocked(state, pending);
                }

                pending = new PendingSnapshot(
                    header.Sequence,
                    ++state.NextSequence,
                    state);
                state.Pending = pending;
            }

            pending.Apply(marketEvent);
        }
    }

    private void FinalizeLocked(InstrumentState state, PendingSnapshot pending)
    {
        state.Pending = null;
        var dto = pending.ToDto(state.InstrumentId);
        state.Latest = dto;
        state.LatestKindsMask = pending.KindsMask;
        state.LastPrice = pending.LastPrice;
        state.Volume = pending.Volume;
        state.Turnover = pending.Turnover;
        state.OpenInterest = pending.OpenInterest;
        state.BidPrice = pending.BidPrice;
        state.BidSize = pending.BidSize;
        state.AskPrice = pending.AskPrice;
        state.AskSize = pending.AskSize;
        for (var index = 0; index < 5; index++)
        {
            state.BidPrices[index] = pending.BidPrices[index];
            state.BidSizes[index] = pending.BidSizes[index];
            state.AskPrices[index] = pending.AskPrices[index];
            state.AskSizes[index] = pending.AskSizes[index];
        }

        foreach (var session in _sessions.Values)
        {
            if (session.Matches(dto.InstrumentId, pending.KindsMask))
            {
                session.Accept(ProjectDepth(dto, session.Depth), _options);
            }
        }

        PushTicks.Add(1);
    }

    private static MarketTickDto ProjectDepth(MarketTickDto tick, int depth) =>
        depth == 5 ? tick : tick with { Bids = null, Asks = null };

    private void FlushAllLocked(bool force)
    {
        var now = Stopwatch.GetTimestamp();
        foreach (var state in _instruments.Values)
        {
            var pending = state.Pending;
            if (pending is not null &&
                (force ||
                 ElapsedMilliseconds(pending.CreatedTimestamp, now) >=
                 _options.SnapshotMergeWindowMilliseconds))
            {
                FinalizeLocked(state, pending);
            }
        }

        foreach (var session in _sessions.Values.ToArray())
        {
            if (!session.TryTakeBatch(now, _options, force, out var ticks, out var failure))
            {
                RemoveFailedSession(session, failure);
                continue;
            }

            if (ticks.Length == 0)
            {
                continue;
            }

            var batch = CreateBatch(ticks, isSnapshot: false);
            if (session.TryEnqueue(batch))
            {
                PushBatches.Add(1);
            }
            else if (session.Mode == MarketPushMode.Raw)
            {
                RemoveFailedSession(session, "Raw 推送出站队列已满。");
            }
            else
            {
                PushDropped.Add(1);
            }
        }
    }

    private void RemoveFailedSession(MarketPushSession session, string? reason)
    {
        _sessions.Remove(session.Id);
        session.Fail(reason ?? "推送会话失败。");
        Connections.Add(-1);
        PushDropped.Add(1);
        _logger.LogWarning(
            "推送会话 {SessionId} 已断开：{Reason}",
            session.Id,
            reason ?? "未知原因");
    }

    private MarketTickDto[] BuildSnapshotLocked(MarketPushSession session)
    {
        var ticks = new List<MarketTickDto>();
        foreach (var state in _instruments.Values)
        {
            if (state.Latest is null)
            {
                continue;
            }

            if (!session.Matches(state.InstrumentId, state.LatestKindsMask))
            {
                continue;
            }

            ticks.Add(ProjectDepth(
                state.Latest with
                {
                    Flags = state.Latest.Flags | MarketTickFlags.Snapshot
                },
                session.Depth));
        }

        return ticks.ToArray();
    }

    private MarketPushBatch CreateBatch(
        MarketTickDto[] ticks,
        bool isSnapshot) =>
        new(
            Interlocked.Increment(ref _batchSequence),
            DateTimeOffset.UtcNow,
            isSnapshot,
            ticks);

    private MarketPushSession CreateSession(
        MarketSubscription subscription,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var instrumentIds = subscription.InstrumentIds;
        if (instrumentIds is not null &&
            instrumentIds.Length > _options.MaxInstrumentsPerSubscription)
        {
            throw new ArgumentException(
                $"单连接最多订阅 {_options.MaxInstrumentsPerSubscription} 个合约。",
                nameof(subscription));
        }

        if (instrumentIds is not null && instrumentIds.Any(id => id <= 0))
        {
            throw new ArgumentException(
                "合约 ID 必须为正整数。",
                nameof(subscription));
        }

        if (!Enum.IsDefined(subscription.Mode))
        {
            throw new ArgumentException(
                "不支持的推送模式。",
                nameof(subscription));
        }

        if (subscription.Depth is not (1 or 5))
        {
            throw new ArgumentException(
                "推送深度仅支持 1 或 5。",
                nameof(subscription));
        }

        if (subscription.Kind is { } kind && !Enum.IsDefined(kind))
        {
            throw new ArgumentException(
                "不支持的事件类型。",
                nameof(subscription));
        }

        var instruments = instrumentIds is { Length: > 0 }
            ? new HashSet<int>(instrumentIds)
            : null;
        return new MarketPushSession(subscription, instruments, _options);
    }

    internal static double ElapsedMilliseconds(long start, long end) =>
        start == 0
            ? double.MaxValue
            : (end - start) * 1000d / Stopwatch.Frequency;

    private sealed class InstrumentState(int instrumentId)
    {
        public int InstrumentId { get; } = instrumentId;
        public long NextSequence;
        public PendingSnapshot? Pending;
        public MarketTickDto? Latest;
        public int LatestKindsMask;
        public decimal? LastPrice;
        public long Volume;
        public decimal? Turnover;
        public decimal? OpenInterest;
        public decimal? BidPrice;
        public long? BidSize;
        public decimal? AskPrice;
        public long? AskSize;
        public decimal?[] BidPrices = new decimal?[5];
        public long?[] BidSizes = new long?[5];
        public decimal?[] AskPrices = new decimal?[5];
        public long?[] AskSizes = new long?[5];
    }

    private sealed class PendingSnapshot
    {
        public PendingSnapshot(
            long sourceSequence,
            long sequence,
            InstrumentState state)
        {
            SourceSequence = sourceSequence;
            Sequence = sequence;
            LastPrice = state.LastPrice;
            Volume = state.Volume;
            Turnover = state.Turnover;
            OpenInterest = state.OpenInterest;
            BidPrice = state.BidPrice;
            BidSize = state.BidSize;
            AskPrice = state.AskPrice;
            AskSize = state.AskSize;
            BidPrices = (decimal?[])state.BidPrices.Clone();
            BidSizes = (long?[])state.BidSizes.Clone();
            AskPrices = (decimal?[])state.AskPrices.Clone();
            AskSizes = (long?[])state.AskSizes.Clone();
            CreatedTimestamp = Stopwatch.GetTimestamp();
        }

        public long SourceSequence { get; }
        public long Sequence { get; }
        public DateTimeOffset ExchangeTime { get; private set; } =
            DateTimeOffset.MinValue;
        public DateTimeOffset ReceiveTime { get; private set; } =
            DateTimeOffset.MinValue;
        public long CreatedTimestamp { get; }
        public int KindsMask { get; private set; }
        public int Flags { get; private set; }
        public decimal? LastPrice { get; private set; }
        public long Volume { get; private set; }
        public decimal? Turnover { get; private set; }
        public decimal? OpenInterest { get; private set; }
        public decimal? BidPrice { get; private set; }
        public long? BidSize { get; private set; }
        public decimal? AskPrice { get; private set; }
        public long? AskSize { get; private set; }
        public decimal?[] BidPrices { get; }
        public long?[] BidSizes { get; }
        public decimal?[] AskPrices { get; }
        public long?[] AskSizes { get; }

        public void Apply(in MarketDataEnvelope marketEvent)
        {
            var header = marketEvent.Header;
            if (header.ExchangeTime > ExchangeTime)
            {
                ExchangeTime = header.ExchangeTime;
            }

            if (header.ReceiveTime > ReceiveTime)
            {
                ReceiveTime = header.ReceiveTime;
            }

            KindsMask |= 1 << (int)header.Kind;
            if ((header.Quality & DataQuality.Corrected) != 0)
            {
                Flags |= MarketTickFlags.Corrected;
            }

            if (header.Quality == DataQuality.None ||
                (header.Quality & DataQuality.Partial) != 0)
            {
                Flags |= MarketTickFlags.Stale;
            }

            if (marketEvent.Trade is { } trade)
            {
                LastPrice = trade.Price;
                Volume = trade.CumulativeVolume ?? Volume;
                Turnover = trade.CumulativeTurnover ?? Turnover;
            }

            if (marketEvent.Quote is { } quote)
            {
                BidPrice = quote.BidPrice;
                BidSize = quote.BidSize;
                AskPrice = quote.AskPrice;
                AskSize = quote.AskSize;
            }

            if (marketEvent.State is { } state)
            {
                OpenInterest = state.OpenInterest ?? OpenInterest;
            }

            if (marketEvent.Depth is { } depth)
            {
                var index = depth.Level - 1;
                if (index is >= 1 and < 5)
                {
                    var bid = depth.Side == DepthSide.Bid;
                    var prices = bid ? BidPrices : AskPrices;
                    var sizes = bid ? BidSizes : AskSizes;
                    if (depth.Operation == DepthOperation.Delete)
                    {
                        prices[index] = null;
                        sizes[index] = null;
                    }
                    else
                    {
                        prices[index] = depth.Price;
                        sizes[index] = depth.Size;
                    }
                }
            }
        }

        public MarketTickDto ToDto(int instrumentId) =>
            new(
                instrumentId,
                Sequence,
                ExchangeTime.ToUnixTimeMilliseconds(),
                ReceiveTime.ToUnixTimeMilliseconds(),
                LastPrice,
                Volume,
                Turnover,
                OpenInterest,
                BidPrice,
                BidSize,
                AskPrice,
                AskSize,
                Flags)
            {
                Bids = BuildDepth(BidPrice, BidSize, BidPrices, BidSizes),
                Asks = BuildDepth(AskPrice, AskSize, AskPrices, AskSizes)
            };

        private static MarketPushDepthLevel[] BuildDepth(
            decimal? firstPrice,
            long? firstSize,
            decimal?[] prices,
            long?[] sizes)
        {
            var levels = new MarketPushDepthLevel[5];
            levels[0] = new MarketPushDepthLevel(firstPrice ?? 0m, firstSize ?? 0);
            for (var index = 1; index < 5; index++)
            {
                levels[index] = new MarketPushDepthLevel(
                    prices[index] ?? 0m,
                    sizes[index] ?? 0);
            }

            return levels;
        }
    }
}

internal sealed class MarketPushSession
{
    public MarketPushSession(
        MarketSubscription subscription,
        HashSet<int>? instruments,
        MarketPushOptions options)
    {
        Subscription = subscription;
        Instruments = instruments;
        Mode = subscription.Mode;
        Kind = subscription.Kind;
        Depth = subscription.Depth;
        Outbound = Channel.CreateBounded<MarketPushBatch>(
            new BoundedChannelOptions(options.OutboundQueueBatches)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait
            });
    }

    public Guid Id { get; } = Guid.NewGuid();
    public MarketSubscription Subscription { get; }
    public int Depth { get; }
    public HashSet<int>? Instruments { get; }
    public MarketEventKind? Kind { get; }
    public MarketPushMode Mode { get; }
    public Channel<MarketPushBatch> Outbound { get; }
    public Dictionary<int, MarketTickDto> Latest { get; } = [];
    public Queue<MarketTickDto> Raw { get; } = new();
    public long LastFlushTimestamp;
    public bool Overflowed { get; private set; }

    public bool Matches(int instrumentId, int kindsMask)
    {
        if (Instruments is not null && !Instruments.Contains(instrumentId))
        {
            return false;
        }

        return Kind is not { } kind ||
            (kindsMask & (1 << (int)kind)) != 0;
    }

    public void Accept(MarketTickDto tick, MarketPushOptions options)
    {
        if (Mode == MarketPushMode.Latest)
        {
            if (Latest.TryGetValue(tick.InstrumentId, out var existing) &&
                existing.Sequence != tick.Sequence)
            {
                tick = tick with
                {
                    Flags = tick.Flags | MarketTickFlags.Coalesced
                };
            }

            Latest[tick.InstrumentId] = tick;
            return;
        }

        Raw.Enqueue(tick);
        if (Raw.Count > options.MaxRawQueueLength)
        {
            Overflowed = true;
        }
    }

    public bool TryEnqueue(MarketPushBatch batch) =>
        Outbound.Writer.TryWrite(batch);

    public bool TryTakeBatch(
        long now,
        MarketPushOptions options,
        bool force,
        out MarketTickDto[] ticks,
        out string? failure)
    {
        ticks = [];
        failure = null;
        var interval = Mode == MarketPushMode.Latest
            ? options.LatestBatchIntervalMilliseconds
            : options.RawBatchIntervalMilliseconds;
        if (!force &&
            MarketPushService.ElapsedMilliseconds(LastFlushTimestamp, now) <
            interval)
        {
            return true;
        }

        if (Overflowed)
        {
            failure = "Raw 推送队列溢出，客户端需要重新订阅。";
            return false;
        }

        if (Mode == MarketPushMode.Latest)
        {
            if (Latest.Count == 0)
            {
                return true;
            }

            ticks = Latest.Values.ToArray();
            Latest.Clear();
        }
        else
        {
            if (Raw.Count == 0)
            {
                return true;
            }

            var count = Math.Min(Raw.Count, options.MaxBatchSize);
            ticks = new MarketTickDto[count];
            for (var index = 0; index < count; index++)
            {
                ticks[index] = Raw.Dequeue();
            }
        }

        LastFlushTimestamp = now;
        return true;
    }

    public void Complete() => Outbound.Writer.TryComplete();

    public void Fail(string reason) =>
        Outbound.Writer.TryComplete(new InvalidOperationException(reason));
}

public sealed class MarketPushStream :
    IAsyncEnumerable<MarketPushBatch>,
    IAsyncDisposable
{
    private readonly MarketPushService _service;
    private readonly MarketPushSession _session;

    internal MarketPushStream(
        MarketPushService service,
        MarketPushSession session)
    {
        _service = service;
        _session = session;
    }

    public IAsyncEnumerator<MarketPushBatch> GetAsyncEnumerator(
        CancellationToken cancellationToken = default) =>
        _session.Outbound.Reader
            .ReadAllAsync(cancellationToken)
            .GetAsyncEnumerator(cancellationToken);

    public ValueTask DisposeAsync()
    {
        _service.Unsubscribe(_session);
        return ValueTask.CompletedTask;
    }
}
