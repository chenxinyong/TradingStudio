using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Aggregation;
using TradingStudio.MarketData.Archive.Parquet;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Observability;
using TradingStudio.MarketData.Persistence.DuckDB;
using TradingStudio.MarketData.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TradingStudio.MarketData.Worker;

public sealed class MarketDataWorker : BackgroundService
{
    private readonly WorkerOptions _options;
    private readonly WorkerHealth _health;
    private readonly ILogger<MarketDataWorker> _logger;
    private readonly IHostEnvironment _environment;
    private readonly IHostApplicationLifetime _hostApplicationLifetime;
    private readonly DuckDbRawMarketDataStore _store;
    private readonly MarketEventHub _eventHub;
    private readonly ParquetArchive _archive;
    private readonly MarketDataMetrics _metrics;
    private long _lastRawWritten;
    private long _lastRawDropped;
    private long _lastBarWritten;
    private long _lastBarDropped;
    private long _lastEventsReceived;
    private RawMarketDataWriter? _writer;
    private MinuteBarWriter? _barWriter;
    private WorkerEventRouter? _router;
    private FtdcTdSession? _tradingSession;
    private InstrumentCatalog? _catalog;
    private readonly List<ReconnectController> _marketControllers = [];
    private readonly Dictionary<int, ReconnectController> _shardControllers = [];
    private readonly object _planLock = new();
    private List<SubscriptionPlanItem> _activePlan = [];
    private readonly Dictionary<string, SubscriptionPlanItem> _archivePlan =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly InstrumentFreshnessTracker _freshness = new();
    private readonly ShardReconnectTracker _reconnectTracker = new();
    private ITradingCalendar? _tradingCalendar;
    private SessionCalendar[] _sessionCalendars = [];
    private long _lastUniverseRefreshTicks;
    private readonly Dictionary<int, (CtpMarketDataSession Session, long Received, long Queued, long Dropped)> _lastCtpMetrics = [];
    private readonly Dictionary<int, long> _lastCtpDropLogTicks = [];
    private long _ctpDroppedTotal;
    private long _lastHubDropped;
    private long _lastRouterErrors;
    private long _lastRouterRawDrops;
    private long _lastRouterBarDrops;
    private int _archiveInProgress;
    private int _archivedThroughDayNumber;
    private long _archiveRetryAfterTicks;
    private Task? _archiveTask;
    private int _universeRefreshInProgress;

    public MarketDataWorker(
        IOptions<WorkerOptions> options,
        WorkerHealth health,
        ILogger<MarketDataWorker> logger,
        IHostEnvironment environment,
        IHostApplicationLifetime hostApplicationLifetime,
        DuckDbRawMarketDataStore store,
        MarketEventHub eventHub,
        ParquetArchive archive,
        MarketDataMetrics metrics)
    {
        _options = options.Value;
        _health = health;
        _health.SetFreshnessPolicy(
            TimeSpan.FromSeconds(_options.StaleTickGraceSeconds));
        _health.SetBarFreshnessPolicy(
            TimeSpan.FromSeconds(_options.BarStaleGraceSeconds));
        _logger = logger;
        _environment = environment;
        _hostApplicationLifetime = hostApplicationLifetime ??
            throw new ArgumentNullException(nameof(hostApplicationLifetime));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _eventHub = eventHub ?? throw new ArgumentNullException(nameof(eventHub));
        _archive = archive ?? throw new ArgumentNullException(nameof(archive));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Exception? executionFailure = null;
        try
        {
            ResolveRelativePaths();
            _tradingCalendar = TradingCalendarLoader.Load(
                _options.TradingCalendarPath,
                _logger);
            if (_options.AutoDiscover && _tradingCalendar is null)
            {
                throw new InvalidOperationException(
                    "全市场自动发现必须加载交易日历；请检查 " +
                    $"MarketData:TradingCalendarPath={_options.TradingCalendarPath}。");
            }

            _logger.LogInformation(
                "行情采集服务启动：数据库={DatabasePath}，健康文件={HealthPath}，" +
                "归档目录={ArchivePath}，自动发现={AutoDiscover}，" +
                "配置合约=[{Instruments}]，分片={Shards}，" +
                "Raw 队列={RawQueue}，分钟线队列={BarQueue}，批量={BatchSize}，" +
                "健康间隔={HealthIntervalSeconds} 秒，归档时间={ArchiveSchedule}。",
                _options.DatabasePath,
                _options.HealthPath,
                _options.ArchivePath,
                _options.AutoDiscover,
                string.Join(", ", _options.Instruments),
                _options.MdShards,
                _options.RawQueueCapacity,
                _options.BarQueueCapacity,
                _options.BatchSize,
                _options.HealthIntervalSeconds,
                _options.ArchiveSchedule);
            await _store.OpenAsync(stoppingToken);
            _logger.LogInformation(
                "行情数据库已打开：{DatabasePath}。",
                _options.DatabasePath);
            var checkpoint = await _store.GetCheckpointAsync(stoppingToken);
            var eventSequence = new MarketEventSequence(checkpoint ?? 0);
            _logger.LogInformation(
                "持久化 checkpoint={Checkpoint}，事件序列从 {NextSequence} 开始。",
                checkpoint ?? 0,
                eventSequence.Current + 1);
            var settings = WorkerOptionsLoader.CreateCtpSettings(_options);
            var frontPool = new CtpMdFrontPool(
                WorkerOptionsLoader.ResolveMdFronts(_options));
            _logger.LogInformation(
                "行情前置池：{Count} 个，[Fronts={Fronts}]。",
                frontPool.Count,
                string.Join(", ", frontPool.Fronts));
            _logger.LogInformation("CTP 配置：{Settings}", settings);
            var catalog = new InstrumentCatalog();
            _catalog = catalog;
            var flowRoot = Path.Combine(
                Path.GetTempPath(),
                "TradingStudio.MarketData.Worker",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(flowRoot);
            using var discoveryActivity =
                MarketDataDiagnostics.Source.StartActivity("td-discovery");
            var plan = await DiscoverSubscriptionPlanAsync(
                settings,
                catalog,
                Path.Combine(flowRoot, "td"),
                stoppingToken);
            SetActivePlan(plan);
            foreach (var item in plan)
            {
                _archivePlan[PlanKey(item)] = item;
            }

            await PersistInstrumentCatalogAsync(plan, stoppingToken);
            _freshness.UpdatePlan(plan);
            _sessionCalendars = BuildSessionCalendars(
                _archivePlan.Values);
            var shardCount = _options.AutoDiscover
                ? _options.MdShards
                : plan
                    .Select(item => item.ShardIndex)
                    .Distinct()
                    .Count();
            discoveryActivity?.SetTag("marketdata.instruments", plan.Count);
            discoveryActivity?.SetTag("marketdata.shards", shardCount);
            _logger.LogInformation(
                "TD 合约发现完成：共 {Count} 个合约，{Shards} 个分片。",
                plan.Count,
                shardCount);
            var shardDistribution = plan
                .GroupBy(item => item.ShardIndex)
                .OrderBy(group => group.Key)
                .Select(group => $"分片{group.Key}={group.Count()}")
                .ToArray();
            _logger.LogInformation(
                "订阅计划：{Count} 个合约，{Shards} 个分片，分布=[{Distribution}]。",
                plan.Count,
                shardCount,
                string.Join(", ", shardDistribution));
            foreach (var item in plan)
            {
                _logger.LogDebug(
                    "订阅明细：合约={Instrument}，CTP={Contract}，到期={Expiry}，分片={Shard}。",
                    item.Definition.Key.Symbol,
                    item.Contract.InstrumentId,
                    item.Contract.Expiry?.ToString("yyyyMMdd") ?? "无",
                    item.ShardIndex);
            }

            var recovery = new WorkerRecoveryService(
                catalog,
                _store,
                _store,
                _store,
                _tradingCalendar);
            var recoveryEnd = DateTimeOffset.Now;
            var recoveryStart = recoveryEnd.AddDays(-2);
            using var recoveryActivity =
                MarketDataDiagnostics.Source.StartActivity("startup-recovery");
            recoveryActivity?.SetTag(
                "marketdata.start",
                recoveryStart.ToString("O"));
            recoveryActivity?.SetTag(
                "marketdata.end",
                recoveryEnd.ToString("O"));
            _logger.LogInformation(
                "开始启动恢复：范围 {Start:yyyy-MM-dd HH:mm:ss} ~ {End:yyyy-MM-dd HH:mm:ss}。",
                recoveryStart,
                recoveryEnd);
            var recoveryTimer = Stopwatch.StartNew();
            var recoveredBars = await recovery.RecoverAsync(
                plan,
                recoveryStart,
                recoveryEnd,
                stoppingToken);
            recoveryTimer.Stop();
            _metrics.RecoveryDurationSeconds.Record(
                recoveryTimer.Elapsed.TotalSeconds);
            recoveryActivity?.SetTag(
                "marketdata.minute_bars",
                recoveredBars);
            _logger.LogInformation(
                "启动恢复完成：重建 {Count} 根分钟 K 线，耗时 {ElapsedMs:F1} ms。",
                recoveredBars,
                recoveryTimer.Elapsed.TotalMilliseconds);

            _writer = new RawMarketDataWriter(
                _store,
                "FtdcNet.CTP 1.5.0",
                _options.RawQueueCapacity,
                _options.BatchSize,
                disposeStore: false,
                batchCompleted: (seconds, succeeded) =>
                {
                    if (succeeded)
                    {
                        _metrics.RawBatchCommitSeconds.Record(seconds);
                    }
                    else
                    {
                        _metrics.RawBatchFailed.Add(1);
                    }
                });
            _barWriter = new MinuteBarWriter(
                _store,
                _store,
                _options.BarQueueCapacity,
                Math.Max(1, _options.BatchSize / 10),
                catalog: catalog,
                tradingCalendar: _tradingCalendar,
                rebuildDerivedBars: _options.LiveDerivedRebuild,
                batchCompleted: (seconds, succeeded) =>
                {
                    if (succeeded)
                    {
                        _metrics.BarBatchCommitSeconds.Record(seconds);
                    }
                    else
                    {
                        _metrics.BarBatchFailed.Add(1);
                    }
                });
            _logger.LogInformation(
                "写入器已启动：Raw 队列容量={RawQueue}，分钟线队列容量={BarQueue}。",
                _options.RawQueueCapacity,
                _options.BarQueueCapacity);
            var router = new WorkerEventRouter(
                _writer,
                _barWriter,
                _eventHub,
                catalog,
                _tradingCalendar);
            _router = router;
            var hydrateTimer = Stopwatch.StartNew();
            await recovery.HydrateAsync(
                router.Aggregator,
                plan,
                recoveryStart,
                recoveryEnd,
                stoppingToken);
            hydrateTimer.Stop();
            _metrics.RecoveryDurationSeconds.Record(
                hydrateTimer.Elapsed.TotalSeconds);
            _logger.LogInformation(
                "活跃分钟恢复完成，耗时 {ElapsedMs:F1} ms，开始连接行情前置。",
                hydrateTimer.Elapsed.TotalMilliseconds);
            long lastTickTicks = DateTimeOffset.MinValue.Ticks;
            long lastReceiveTicks = DateTimeOffset.MinValue.Ticks;
            long eventCount = 0;
            var archiveService = new WorkerArchiveService(
                _store,
                _store,
                _store,
                _archive,
                Path.Combine(_options.ArchivePath, "archive-state.txt"),
                _tradingCalendar);
            var archiveTime = TimeOnly.Parse(_options.ArchiveSchedule);
            var archivedThrough =
                await archiveService.ReadArchivedThroughAsync(stoppingToken);
            Interlocked.Exchange(
                ref _archivedThroughDayNumber,
                archivedThrough?.DayNumber ?? 0);
            _logger.LogInformation(
                "归档游标：{ArchivedThrough}；每日归档时间={ArchiveSchedule}。",
                archivedThrough?.ToString("yyyyMMdd") ??
                    "无（从上一个交易日开始）",
                _options.ArchiveSchedule);
            _health.SetExpectedShardCount(shardCount);
            _metrics.UpdateConfiguration(
                _options.RawQueueCapacity,
                _options.BarQueueCapacity);
            foreach (var shardIndex in Enumerable.Range(0, shardCount))
            {
                var shardItems = plan
                    .Where(item => item.ShardIndex == shardIndex)
                    .ToArray();
                var shardTag = new KeyValuePair<string, object?>(
                    "shard",
                    shardIndex);
                var generation = 0;
                var controller = new ReconnectController(
                    () =>
                    {
                        var sessionGeneration = Interlocked.Increment(
                            ref generation);
                        var front = frontPool.GetFront(
                            shardIndex,
                            sessionGeneration);
                        return new CtpMarketDataSession(
                            settings with
                            {
                                MarketDataFrontAddress = front
                            },
                            Path.Combine(
                                flowRoot,
                                $"md-{shardIndex}-{sessionGeneration}"),
                            catalog,
                        reason =>
                        {
                            var rejected =
                                _health.IncrementRejectedSnapshot();
                            _metrics.TicksRejected.Add(1, shardTag);
                            if (rejected == 1 || rejected % 100 == 0)
                            {
                                MarketDataLog.SnapshotRejected(
                                    _logger,
                                    shardIndex,
                                    rejected,
                                    reason);
                            }
                        },
                        eventSequence,
                        _options.MaxConsecutiveRejections,
                        _options.SubscriptionBatchSize,
                        _tradingCalendar,
                        TimeSpan.FromSeconds(
                            _options.SubscriptionTimeoutSeconds),
                        TimeSpan.FromMilliseconds(
                            _options.SubscriptionBatchIntervalMilliseconds));
                    },
                    new ExponentialBackoff(
                        TimeSpan.FromMilliseconds(
                            _options.ReconnectInitialMilliseconds),
                        TimeSpan.FromMilliseconds(
                            _options.ReconnectMaximumMilliseconds)),
                    changed =>
                    {
                        _health.SetConnection(shardIndex, changed);
                        var reconnect = _reconnectTracker.Observe(
                            shardIndex,
                            changed,
                            shardItems.Length);
                        if (reconnect is not null)
                        {
                            MarketDataLog.ShardReconnectCompleted(
                                _logger,
                                reconnect.Shard,
                                reconnect.ReconnectCount,
                                reconnect.Reason,
                                reconnect.Contracts,
                                Math.Round(
                                    reconnect.Outage.TotalSeconds,
                                    1));
                        }

                        var state = DescribeConnectionState(changed.State);
                        switch (changed.State)
                        {
                            case SessionConnectionState.Connected:
                                MarketDataLog.ShardConnected(
                                    _logger,
                                    shardIndex,
                                    changed.Attempt);
                                break;
                            case SessionConnectionState.Disconnected:
                                MarketDataLog.ShardDisconnected(
                                    _logger,
                                    shardIndex,
                                    changed.Attempt,
                                    changed.Reason ?? "未知原因");
                                break;
                            case SessionConnectionState.Reconnecting:
                                MarketDataLog.ShardReconnecting(
                                    _logger,
                                    shardIndex,
                                    changed.Attempt,
                                    changed.Reason ?? "连接中断");
                                break;
                            case SessionConnectionState.Stopped:
                                MarketDataLog.ShardStopped(
                                    _logger,
                                    shardIndex);
                                break;
                            default:
                                MarketDataLog.ShardState(
                                    _logger,
                                    shardIndex,
                                    state,
                                    changed.Attempt);
                                break;
                        }

                        if (changed.State == SessionConnectionState.Reconnecting)
                        {
                            var reconnectItems = GetActivePlanSnapshot()
                                .Where(item =>
                                    item.ShardIndex == shardIndex)
                                .ToArray();
                            foreach (var item in reconnectItems)
                            {
                                router.ResetCumulativeBaseline(
                                    item.Definition.Id);
                            }

                            _metrics.Reconnects.Add(1, shardTag);
                            MarketDataLog.ReconnectBaselineReset(
                                _logger,
                                shardIndex,
                                reconnectItems.Length);
                        }
                    },
                    marketEvent =>
                    {
                        if (marketEvent.Header.Kind ==
                            MarketEventKind.Trade)
                        {
                            _metrics.TicksReceived.Add(1, shardTag);
                        }

                        Interlocked.Increment(ref eventCount);
                        if (marketEvent.Header.Kind ==
                            MarketEventKind.InstrumentState)
                        {
                            _freshness.Mark(
                                marketEvent.Header.Instrument,
                                marketEvent.Header.ExchangeTime,
                                marketEvent.Header.ReceiveTime);
                        }

                        MonotonicTimestamp.UpdateMax(
                            ref lastTickTicks,
                            marketEvent.Header.ExchangeTime.UtcTicks);
                        MonotonicTimestamp.UpdateMax(
                            ref lastReceiveTicks,
                            marketEvent.Header.ReceiveTime.UtcTicks);
                        router.Route(marketEvent);
                    },
                    TimeSpan.FromSeconds(
                        _options.ReconnectStableResetSeconds));
                foreach (var item in shardItems)
                {
                    controller.AddSubscription(item.Contract.InstrumentId);
                }

                _marketControllers.Add(controller);
                _shardControllers[shardIndex] = controller;
                _logger.LogInformation(
                    "启动行情分片 {Shard}：订阅 {Count} 个合约。",
                    shardIndex,
                    shardItems.Length);
                _logger.LogDebug(
                    "分片 {Shard} 合约列表：[{Instruments}]。",
                    shardIndex,
                    string.Join(
                        ", ",
                        shardItems.Select(item =>
                            item.Contract.InstrumentId)));
                using var shardActivity =
                    MarketDataDiagnostics.Source.StartActivity("shard-start");
                shardActivity?.SetTag("marketdata.shard", shardIndex);
                shardActivity?.SetTag(
                    "marketdata.instruments",
                    shardItems.Length);
                if (shardIndex > 0 &&
                    _options.SubscriptionBatchStaggerMilliseconds > 0)
                {
                    await Task.Delay(
                        TimeSpan.FromMilliseconds(
                            shardIndex *
                            (long)_options.SubscriptionBatchStaggerMilliseconds),
                        stoppingToken);
                }

                await controller.StartAsync(stoppingToken);
            }

            _health.SetPersistence(
                checkpoint ?? 0,
                0,
                0);
            Interlocked.Exchange(
                ref _lastUniverseRefreshTicks,
                DateTimeOffset.Now.UtcTicks);
            var staleTickLoggedTicks = DateTimeOffset.MinValue.Ticks;
            var staleTickGate = new StaleTickWarningGate();
            var lastSummaryTicks = 0L;
            while (!stoppingToken.IsCancellationRequested)
            {
                if (File.Exists(_options.StopFilePath))
                {
                    MarketDataLog.StopRequested(
                        _logger,
                        _options.StopFilePath);
                    try
                    {
                        File.Delete(_options.StopFilePath);
                    }
                    catch (Exception exception) when (
                        exception is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning(
                            exception,
                            "删除停止标记失败：{StopFile}。",
                            _options.StopFilePath);
                    }

                    _hostApplicationLifetime.StopApplication();
                    break;
                }

                var metrics = _writer.GetMetrics();
                var barMetrics = _barWriter.GetMetrics();
                if (metrics.Failure is not null)
                {
                    MarketDataLog.RawWriterFailed(
                        _logger,
                        metrics.Failure);
                    throw metrics.Failure;
                }

                if (barMetrics.Failure is not null)
                {
                    MarketDataLog.BarWriterFailed(
                        _logger,
                        barMetrics.Failure);
                    throw barMetrics.Failure;
                }

                if (metrics.Dropped != 0 || barMetrics.Dropped != 0)
                {
                    MarketDataLog.QueueDropped(
                        _logger,
                        metrics.Dropped,
                        barMetrics.Dropped);
                }

                UpdateCounter(
                    _metrics.RawWritten,
                    metrics.Written,
                    ref _lastRawWritten);
                UpdateCounter(
                    _metrics.RawDropped,
                    metrics.Dropped,
                    ref _lastRawDropped);
                UpdateCounter(
                    _metrics.BarsWritten,
                    barMetrics.Written,
                    ref _lastBarWritten);
                UpdateCounter(
                    _metrics.BarsDropped,
                    barMetrics.Dropped,
                    ref _lastBarDropped);
                UpdateCounter(
                    _metrics.EventsReceived,
                    Interlocked.Read(ref eventCount),
                    ref _lastEventsReceived);
                var ctpObservability = UpdateCtpObservability();
                _metrics.UpdateWriterPeaks(
                    metrics.PeakQueueDepth,
                    barMetrics.PeakQueueDepth);
                _metrics.UpdateCommitTimes(
                    metrics.LastCommitAt,
                    barMetrics.LastCommitAt);
                var hubDropped = _router?.DroppedConsumerEvents ?? 0;
                UpdateCounter(
                    _metrics.HubDropped,
                    hubDropped,
                    ref _lastHubDropped);
                var routerErrors = _router?.AggregationErrors ?? 0;
                UpdateCounter(
                    _metrics.RouterErrors,
                    routerErrors,
                    ref _lastRouterErrors);
                if (_router is not null)
                {
                    UpdateCounter(
                        _metrics.RawDropped,
                        _router.RawQueueDrops,
                        ref _lastRouterRawDrops);
                    UpdateCounter(
                        _metrics.BarsDropped,
                        _router.BarQueueDrops,
                        ref _lastRouterBarDrops);
                }
                _health.SetObservability(
                    ctpObservability.DroppedTotal,
                    ctpObservability.QueueDepth,
                    ctpObservability.QueuePeak,
                    metrics.PeakQueueDepth,
                    barMetrics.PeakQueueDepth,
                    hubDropped,
                    routerErrors,
                    metrics.LastCommitAt,
                    barMetrics.LastCommitAt);
                var currentCheckpoint = _store.LastCheckpointSequence;
                _health.SetPersistence(
                    currentCheckpoint,
                    metrics.Written + barMetrics.Written,
                    metrics.Dropped + barMetrics.Dropped);
                var lastTick = FromUtcTicks(
                    Interlocked.Read(ref lastTickTicks));
                var lastReceive = FromUtcTicks(
                    Interlocked.Read(ref lastReceiveTicks));
                var localNow = DateTimeOffset.Now;
                var inSession = HasActiveSession(
                    _sessionCalendars,
                    localNow);
                if (_options.AutoDiscover &&
                    !inSession &&
                    localNow.UtcTicks - Interlocked.Read(
                        ref _lastUniverseRefreshTicks) >=
                    TimeSpan.FromMinutes(
                        _options.UniverseRefreshMinutes).Ticks &&
                    Interlocked.CompareExchange(
                        ref _universeRefreshInProgress, 1, 0) == 0)
                {
                    Interlocked.Exchange(
                        ref _lastUniverseRefreshTicks,
                        localNow.UtcTicks);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await RefreshUniverseAsync(stoppingToken);
                        }
                        catch (OperationCanceledException)
                            when (stoppingToken.IsCancellationRequested)
                        {
                        }
                        catch (Exception exception)
                        {
                            _logger.LogWarning(
                                exception,
                                "合约宇宙刷新失败，继续使用当前订阅集合。");
                        }
                        finally
                        {
                            Interlocked.Exchange(
                                ref _universeRefreshInProgress, 0);
                        }
                    });
                }

                localNow = DateTimeOffset.Now;
                inSession = HasActiveSession(
                    _sessionCalendars,
                    localNow);
                var activePlan = GetActivePlanSnapshot();
                var freshness = _freshness.Summarize(
                    localNow,
                    TimeSpan.FromSeconds(60));
                var receivingInstruments = freshness.Receiving;
                var staleInstruments = inSession
                    ? freshness.Stale
                    : 0;
                var missingInstruments = inSession
                    ? freshness.Missing
                    : 0;
                var activeSubscriptions = _shardControllers.Values
                    .Sum(controller => controller.ActiveSubscriptionCount);
                _health.SetInSession(inSession);
                _health.SetUniverse(
                    activePlan.Count,
                    activeSubscriptions,
                    receivingInstruments,
                    staleInstruments,
                    missingInstruments);
                _metrics.UpdateUniverse(
                    activePlan.Count,
                    activeSubscriptions,
                    receivingInstruments,
                    staleInstruments,
                    missingInstruments,
                    freshness.MaxEventLagSeconds);

                _health.SetPipeline(
                    activePlan.Count,
                    metrics.QueueDepth,
                    barMetrics.QueueDepth,
                    lastTick,
                    _barWriter.LastWrittenBarStart,
                    lastReceive);
                _metrics.UpdatePipeline(
                    metrics.QueueDepth,
                    barMetrics.QueueDepth,
                    lastTick,
                    _health.IsHealthy,
                    currentCheckpoint,
                    inSession,
                    _health.ExpectedShardCount,
                    _health.ConnectedShardCount);
                await _health.WriteAsync(_options.HealthPath, stoppingToken);
                if (lastReceive is { } lastReceiveValue &&
                    staleTickGate.ShouldWarn(
                        localNow,
                        inSession,
                        lastReceiveValue,
                        TimeSpan.FromSeconds(_options.StaleTickGraceSeconds),
                        TimeSpan.FromSeconds(60)))
                {
                    var lastLogged = new DateTimeOffset(
                        Interlocked.Read(ref staleTickLoggedTicks),
                        TimeSpan.Zero);
                    if (lastLogged == DateTimeOffset.MinValue ||
                        localNow - lastLogged > TimeSpan.FromMinutes(1))
                    {
                        MarketDataLog.StaleTick(
                            _logger,
                            (int)(localNow - lastReceiveValue).TotalSeconds,
                            lastReceiveValue.ToString(
                                "yyyy-MM-dd HH:mm:ss"));
                        Interlocked.Exchange(
                            ref staleTickLoggedTicks,
                            localNow.UtcTicks);
                    }
                }

                if (localNow.UtcTicks - lastSummaryTicks >=
                    TimeSpan.FromMinutes(5).Ticks)
                {
                    _logger.LogInformation(
                        "运行状态：合约={Instruments}，Raw 队列={RawQueue}/{RawCapacity}，" +
                        "分钟线队列={BarQueue}/{BarCapacity}，已写入={Written}，" +
                        "丢弃={Dropped}，checkpoint={Checkpoint}，最后 tick={LastTick}，" +
                        "最后 K 线={LastBar}。",
                        ActivePlanCount(),
                        metrics.QueueDepth,
                        _options.RawQueueCapacity,
                        barMetrics.QueueDepth,
                        _options.BarQueueCapacity,
                        metrics.Written + barMetrics.Written,
                        metrics.Dropped + barMetrics.Dropped,
                        currentCheckpoint,
                        lastTick?.ToString("yyyy-MM-dd HH:mm:ss") ?? "无",
                        _barWriter.LastWrittenBarStart?
                            .ToString("yyyy-MM-dd HH:mm:ss") ?? "无");
                    lastSummaryTicks = localNow.UtcTicks;
                }

                var candidateDay = DateOnly.FromDateTime(
                    localNow.Date.AddDays(-1));
                if (TimeOnly.FromDateTime(localNow.DateTime) >= archiveTime &&
                    Interlocked.Read(ref _archiveRetryAfterTicks) <= localNow.UtcTicks &&
                    Interlocked.CompareExchange(ref _archiveInProgress, 1, 0) == 0)
                {
                    var archivedThroughDay = Volatile.Read(
                        ref _archivedThroughDayNumber);
                    var nextDay = archivedThroughDay > 0
                        ? DateOnly.FromDayNumber((int)archivedThroughDay).AddDays(1)
                        : candidateDay;
                    if (nextDay <= candidateDay)
                    {
                        _archiveTask = RunArchiveTaskAsync(
                            archiveService,
                            nextDay,
                            stoppingToken);
                    }
                    else
                    {
                        Interlocked.Exchange(ref _archiveInProgress, 0);
                    }
                }

                await Task.Delay(
                    TimeSpan.FromSeconds(_options.HealthIntervalSeconds),
                    stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            executionFailure = exception;
            _health.SetFailure(exception);
            MarketDataLog.UnhandledException(_logger, exception);
            await _health.WriteAsync(_options.HealthPath, CancellationToken.None);
            throw;
        }
        finally
        {
            _logger.LogInformation("行情采集服务开始停止……");
            if (_archiveTask is not null)
            {
                try
                {
                    await _archiveTask.WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "等待后台归档停止失败。");
                }
            }

            Exception? cleanupFailure = null;
            foreach (var controller in _marketControllers)
            {
                try
                {
                    await controller.StopAsync();
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                    _logger.LogError(
                        exception,
                        "停止行情分片失败。");
                }
                try
                {
                    await controller.DisposeAsync();
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                    _logger.LogError(
                        exception,
                        "释放行情分片失败。");
                }
            }

            _logger.LogInformation("所有行情分片已停止，开始排空写入队列。");
            _logger.LogInformation(
                "排空前进度：分钟线队列={BarQueue}，Raw 队列={RawQueue}。",
                _barWriter?.GetMetrics().QueueDepth ?? 0,
                _writer?.GetMetrics().QueueDepth ?? 0);
            try
            {
                _tradingSession?.Dispose();
                if (_barWriter is not null)
                {
                    try
                    {
                        _router?.Flush();
                    }
                    finally
                    {
                        await _barWriter.DisposeAsync();
                    }
                }
            }
            catch (Exception exception)
            {
                cleanupFailure ??= exception;
                _logger.LogError(exception, "排空分钟线队列失败。");
            }

            if (_barWriter is not null)
            {
                var barMetrics = _barWriter.GetMetrics();
                _logger.LogInformation(
                    "分钟线队列已排空：写入 {Written} 条，丢弃 {Dropped} 条。",
                    barMetrics.Written,
                    barMetrics.Dropped);
            }

            try
            {
                if (_writer is not null)
                {
                    await _writer.DisposeAsync();
                }
            }
            catch (Exception exception)
            {
                cleanupFailure ??= exception;
                _logger.LogError(exception, "排空 Raw 行情队列失败。");
            }

            if (_writer is not null)
            {
                var rawMetrics = _writer.GetMetrics();
                _logger.LogInformation(
                    "Raw 行情队列已排空：写入 {Written} 条，丢弃 {Dropped} 条。",
                    rawMetrics.Written,
                    rawMetrics.Dropped);
            }

            _logger.LogInformation("行情采集服务已停止。");
            if (cleanupFailure is not null)
            {
                _health.SetFailure(cleanupFailure);
                await _health.WriteAsync(
                    _options.HealthPath,
                    CancellationToken.None);
                if (executionFailure is null)
                {
                    throw new InvalidOperationException(
                        "行情采集服务停止失败。",
                        cleanupFailure);
                }
            }
        }
    }

    private async Task RunArchiveTaskAsync(
        WorkerArchiveService archiveService,
        DateOnly nextDay,
        CancellationToken cancellationToken)
    {
        try
        {
            _health.SetArchiveStatus("Running");
            var partitionCount = 0;
            if (nextDay.DayOfWeek is (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                _logger.LogInformation(
                    "跳过周末 {TradingDay}，归档游标推进。",
                    nextDay);
            }
            else
            {
                _logger.LogInformation(
                    "后台归档开始：交易日 {TradingDay}……",
                    nextDay);
                using var archiveActivity =
                    MarketDataDiagnostics.Source.StartActivity("archive-day");
                archiveActivity?.SetTag(
                    "marketdata.trading_day",
                    nextDay.ToString("yyyyMMdd"));
                var archiveTimer = Stopwatch.StartNew();
                partitionCount = await archiveService.ArchiveDayAsync(
                    GetArchivePlanSnapshot(),
                    nextDay,
                    cancellationToken);
                archiveTimer.Stop();
                _metrics.ArchiveDurationSeconds.Record(
                    archiveTimer.Elapsed.TotalSeconds,
                    new KeyValuePair<string, object?>(
                        "trading.day",
                        nextDay.ToString("yyyyMMdd")));
                var peakWorkingSet = Process.GetCurrentProcess().PeakWorkingSet64;
                _metrics.UpdateArchivePeakWorkingSet(peakWorkingSet);
                _logger.LogInformation(
                    "归档观测：交易日 {TradingDay}，耗时 {ElapsedSeconds:F1}s，" +
                    "分区 {Partitions}，峰值工作集 {PeakWorkingSetMb:F1} MB，" +
                    "raw读 {RawReadSeconds:F1}s，raw写 {RawWriteSeconds:F1}s，" +
                    "bars读 {BarsReadSeconds:F1}s，bars写 {BarsWriteSeconds:F1}s，" +
                    "校验 {VerifySeconds:F1}s。",
                    nextDay,
                    archiveTimer.Elapsed.TotalSeconds,
                    partitionCount,
                    peakWorkingSet / 1024d / 1024d,
                    archiveService.LastRawReadSeconds,
                    archiveService.LastRawWriteSeconds,
                    archiveService.LastBarsReadSeconds,
                    archiveService.LastBarsWriteSeconds,
                    archiveService.LastVerifySeconds);
                archiveActivity?.SetTag(
                    "marketdata.partitions",
                    partitionCount);
                try
                {
                    var quality = new DailyQualityService(
                        _store,
                        _logger,
                        _options.QualityReportPath,
                        _tradingCalendar);
                    var qualityReport = await quality.BuildAsync(
                        nextDay,
                        GetArchivePlanSnapshot(),
                        cancellationToken);
                    _metrics.UpdateQuality(qualityReport.Coverage);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(
                        exception,
                        "数据质量报告生成失败：交易日 {TradingDay}。",
                        nextDay);
                }
            }

            if (partitionCount == 0 && nextDay.DayOfWeek is not (
                DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                _logger.LogWarning(
                    "交易日 {TradingDay} 归档无数据；游标不推进，等待下个周期重试。",
                    nextDay);
                _health.SetArchiveStatus("Failed", "无数据");
                Interlocked.Exchange(
                    ref _archiveRetryAfterTicks,
                    DateTimeOffset.UtcNow.AddMinutes(5).UtcTicks);
                return;
            }

            await archiveService.WriteArchivedThroughAsync(
                nextDay,
                cancellationToken);
            Interlocked.Exchange(
                ref _archivedThroughDayNumber,
                nextDay.DayNumber);
            if (partitionCount > 0)
            {
                _health.SetArchivedDay(nextDay);
                _logger.LogInformation(
                    "后台归档完成：交易日 {TradingDay}，共 {Partitions} 个分区。",
                    nextDay,
                    partitionCount);
            }

            _health.SetArchiveStatus("Succeeded");
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            _health.SetArchiveStatus("Cancelled");
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                exception,
                "后台归档失败：交易日 {TradingDay}；采集继续，游标不推进。",
                nextDay);
            _health.SetArchiveStatus("Failed", exception.Message);
            Interlocked.Exchange(
                ref _archiveRetryAfterTicks,
                DateTimeOffset.UtcNow.AddMinutes(5).UtcTicks);
        }
        finally
        {
            Interlocked.Exchange(ref _archiveInProgress, 0);
        }
    }

    private (long DroppedTotal, long QueueDepth, long QueuePeak) UpdateCtpObservability()
    {
        long queueDepth = 0;
        var queuePeak = 0;
        foreach (var pair in _shardControllers)
        {
            if (pair.Value.ActiveSession is not CtpMarketDataSession session)
            {
                continue;
            }

            CtpMdMetrics metrics;
            try
            {
                metrics = session.GetMetrics();
            }
            catch (ObjectDisposedException)
            {
                continue;
            }

            if (!_lastCtpMetrics.TryGetValue(pair.Key, out var previous) ||
                !ReferenceEquals(previous.Session, session))
            {
                previous = (session, 0, 0, 0);
            }

            var shardTag = new KeyValuePair<string, object?>("shard", pair.Key);
            var receivedDelta = metrics.Received >= previous.Received
                ? metrics.Received - previous.Received
                : metrics.Received;
            var queuedDelta = metrics.Queued >= previous.Queued
                ? metrics.Queued - previous.Queued
                : metrics.Queued;
            var droppedDelta = metrics.Dropped >= previous.Dropped
                ? metrics.Dropped - previous.Dropped
                : metrics.Dropped;
            if (receivedDelta > 0)
            {
                _metrics.CtpTicksReceived.Add(receivedDelta, shardTag);
            }

            if (queuedDelta > 0)
            {
                _metrics.CtpTicksQueued.Add(queuedDelta, shardTag);
            }

            if (droppedDelta > 0)
            {
                _metrics.CtpTicksDropped.Add(droppedDelta, shardTag);
                _ctpDroppedTotal += droppedDelta;
                var gapDetails =
                    $"shard={pair.Key}, droppedDelta={droppedDelta}, " +
                    $"queueDepth={metrics.QueueDepth}, peak={metrics.PeakQueueDepth}";
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _store.RecordGapAsync(
                            new RawMarketDataGap(
                                null,
                                null,
                                "Ingest",
                                "CtpQueueFull",
                                DateTimeOffset.UtcNow,
                                gapDetails),
                            CancellationToken.None);
                    }
                    catch (Exception exception)
                    {
                        _logger.LogWarning(
                            exception,
                            "写入 CTP 队列丢弃缺口记录失败。");
                    }
                });
                var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
                if (!_lastCtpDropLogTicks.TryGetValue(pair.Key, out var lastLog) ||
                    nowTicks - lastLog >= TimeSpan.FromSeconds(10).Ticks)
                {
                    _lastCtpDropLogTicks[pair.Key] = nowTicks;
                    _logger.LogWarning(
                        "CTP 行情队列丢弃：分片 {Shard} 新增 {Delta} 条，累计 {Total} 条，" +
                        "当前队列深度 {QueueDepth}，峰值 {PeakQueueDepth}。",
                        pair.Key,
                        droppedDelta,
                        _ctpDroppedTotal,
                        metrics.QueueDepth,
                        metrics.PeakQueueDepth);
                }
            }

            _lastCtpMetrics[pair.Key] = (
                session,
                metrics.Received,
                metrics.Queued,
                metrics.Dropped);
            queueDepth += metrics.QueueDepth;
            queuePeak = Math.Max(queuePeak, metrics.PeakQueueDepth);
        }

        _metrics.UpdateCtpQueue((int)Math.Min(int.MaxValue, queueDepth), queuePeak);
        return (_ctpDroppedTotal, queueDepth, queuePeak);
    }

    private static void UpdateCounter(
        Counter<long> counter,
        long current,
        ref long previous)
    {
        var delta = current - previous;
        if (delta <= 0)
        {
            return;
        }

        counter.Add(delta);
        previous = current;
    }

    private static bool HasActiveSession(
        IReadOnlyCollection<SessionCalendar> calendars,
        DateTimeOffset now)
    {
        foreach (var calendar in calendars)
        {
            if (calendar.TryResolve(now, out _))
            {
                return true;
            }
        }

        return false;
    }

    private static string DescribeConnectionState(
        SessionConnectionState state) =>
        state switch
        {
            SessionConnectionState.Stopped => "已停止",
            SessionConnectionState.Connecting => "连接中",
            SessionConnectionState.Connected => "已连接",
            SessionConnectionState.Disconnected => "已断开",
            SessionConnectionState.Reconnecting => "重连中",
            SessionConnectionState.Faulted => "故障",
            _ => state.ToString()
        };

    private void ResolveRelativePaths()
    {
        _options.DatabasePath = ResolvePath(_options.DatabasePath);
        _options.HealthPath = ResolvePath(_options.HealthPath);
        _options.ArchivePath = ResolvePath(_options.ArchivePath);
        _options.StopFilePath = ResolvePath(_options.StopFilePath);
        if (!string.IsNullOrWhiteSpace(_options.ContractCachePath))
        {
            _options.ContractCachePath =
                ResolvePath(_options.ContractCachePath);
        }

        if (!string.IsNullOrWhiteSpace(_options.UniverseRegistryPath))
        {
            _options.UniverseRegistryPath =
                ResolvePath(_options.UniverseRegistryPath);
        }

        if (!string.IsNullOrWhiteSpace(_options.QualityReportPath))
        {
            _options.QualityReportPath =
                ResolvePath(_options.QualityReportPath);
        }

        if (!string.IsNullOrWhiteSpace(_options.TradingCalendarPath))
        {
            _options.TradingCalendarPath =
                ResolvePath(_options.TradingCalendarPath);
        }
    }

    private string ResolvePath(string path) =>
        WorkerOptionsLoader.ResolvePath(
            _environment.ContentRootPath,
            path);

    private async ValueTask<IReadOnlyList<SubscriptionPlanItem>>
        DiscoverSubscriptionPlanAsync(
            CtpSettings settings,
            InstrumentCatalog catalog,
            string flowPath,
            CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(flowPath);
        _logger.LogInformation("正在登录 TD 前置并发现合约……");
        _tradingSession = new FtdcTdSession(settings, flowPath);
        using var loginTimeout = new CancellationTokenSource(
            TimeSpan.FromMinutes(1));
        using var login = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            loginTimeout.Token);
        try
        {
            await _tradingSession.ConnectAsync(login.Token);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            var message =
                $"TD 登录超时（60 秒）：前置 {settings.TradingFrontAddress} 未响应。" +
                "请检查前置地址与服务时段（SimNow 第一套 30001/30011 仅交易时段开放，" +
                "7×24 环境为 40001/40011），并确认账号未在其他客户端登录。";
            MarketDataLog.TradingLoginFailed(
                _logger,
                settings.TradingFrontAddress,
                message);
            throw new TimeoutException(message);
        }
        catch (IOException exception)
        {
            MarketDataLog.TradingLoginFailed(
                _logger,
                settings.TradingFrontAddress,
                exception.Message);
            throw;
        }

        _logger.LogInformation("TD 登录成功，开始查询合约。");
        if (_options.AutoDiscover)
        {
            return await DiscoverUniversePlanAsync(
                catalog,
                cancellationToken);
        }

        _logger.LogInformation("按配置查询指定合约。");
        var discovered = new List<CtpInstrument>();
        var cachePath = WorkerOptionsLoader.ResolveContractCachePath(_options);
        if (!string.IsNullOrWhiteSpace(cachePath) &&
            !Path.IsPathRooted(cachePath))
        {
            cachePath = WorkerOptionsLoader.ResolvePath(
                _environment.ContentRootPath,
                cachePath);
        }

        IReadOnlyList<CtpInstrument>? cached = null;
        foreach (var requested in WorkerOptionsLoader.NormalizeInstruments(_options))
        {
            var candidates =
                WorkerOptionsLoader.GetInstrumentQueryCandidates(requested);
            _logger.LogInformation(
                "查询合约 {Requested}，候选=[{Candidates}]。",
                requested,
                string.Join(", ", candidates));
            CtpInstrument? match = null;
            foreach (var candidate in candidates)
            {
                match = await QueryContractWithRetryAsync(
                    requested,
                    candidate,
                    cancellationToken);
                if (match is not null)
                {
                    break;
                }
            }

            if (match is not null)
            {
                _logger.LogInformation(
                    "合约 {Requested} 匹配到 CTP {Contract}（到期 {Expiry}）。",
                    requested,
                    match.InstrumentId,
                    match.Expiry?.ToString("yyyyMMdd") ?? "无");
            }

            if (match is null)
            {
                if (_options.AllowContractCacheFallback &&
                    !string.IsNullOrWhiteSpace(cachePath))
                {
                    if (!File.Exists(cachePath))
                    {
                        throw new InvalidOperationException(
                            $"未找到合约缓存文件：{cachePath}");
                    }

                    cached ??= WorkerOptionsLoader.LoadCachedContracts(cachePath);
                    var cachedMatches = cached
                        .Where(instrument =>
                            WorkerSubscriptionPlanner.Matches(
                                requested,
                                instrument))
                        .ToArray();
                    if (cachedMatches.Length > 1)
                    {
                        throw new InvalidOperationException(
                            $"合约缓存中“{requested}”存在多个匹配，无法确定合约。");
                    }

                    match = cachedMatches.FirstOrDefault();
                    if (match is not null)
                    {
                        _logger.LogWarning(
                            "TD 未返回合约 {Instrument}，改用本地合约缓存 {Contract}（到期 {Expiry}）。",
                            requested,
                            match.InstrumentId,
                            match.Expiry?.ToString("yyyyMMdd") ?? "无");
                    }
                }
            }

            if (match is null)
            {
                throw new InvalidOperationException(
                    $"TD 合约发现未返回配置的合约“{requested}”。");
            }

            discovered.Add(match);
        }

        return new WorkerSubscriptionPlanner(catalog).Build(
            _options.Instruments,
            discovered,
            _options.MdShards);
    }

    private async ValueTask RefreshUniverseAsync(
        CancellationToken cancellationToken)
    {
        if (_tradingSession is null || _catalog is null)
        {
            return;
        }

        var discovery = new UniverseDiscoveryService(
            _options,
            _logger);
        var contracts = await discovery.DiscoverAsync(
            _tradingSession,
            cancellationToken);
        if (contracts.Count == 0)
        {
            _logger.LogWarning(
                "全市场刷新返回 0 个合约，保留当前订阅集合。");
            return;
        }

        var newPlan = new WorkerSubscriptionPlanner(_catalog)
            .BuildUniverse(contracts, _options.MdShards);
        var previousContracts = GetActivePlanSnapshot()
            .Select(item => item.Contract)
            .ToArray();
        var diff = UniverseRegistry.Diff(previousContracts, contracts);
        _logger.LogInformation(
            "合约宇宙刷新：新增 {Added}，移除 {Removed}，元数据变更 {Changed}。",
            diff.Added,
            diff.Removed,
            diff.MetadataChanged);

        foreach (var pair in _shardControllers
            .OrderBy(pair => pair.Key))
        {
            var desired = newPlan
                .Where(item => item.ShardIndex == pair.Key)
                .Select(item => item.Contract.InstrumentId)
                .ToArray();
            try
            {
                await pair.Value.ApplySubscriptionsAsync(
                    desired,
                    cancellationToken);
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException ||
                !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    exception,
                    "刷新分片 {Shard} 订阅失败，将在下次刷新或重连时重试。",
                    pair.Key);
            }
        }

        await PersistInstrumentCatalogAsync(newPlan, cancellationToken);
        SetActivePlan(newPlan);
        foreach (var item in newPlan)
        {
            _archivePlan[PlanKey(item)] = item;
        }

        _freshness.UpdatePlan(newPlan);
        _sessionCalendars = BuildSessionCalendars(
            _archivePlan.Values);
        try
        {
            new UniverseRegistry().Save(
                _options.UniverseRegistryPath,
                contracts);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                exception,
                "合约宇宙注册表刷新写入失败。");
        }

        _logger.LogInformation(
            "合约宇宙刷新完成：活跃订阅 {Count} 个合约。",
            newPlan.Count);
    }

    private async ValueTask PersistInstrumentCatalogAsync(
        IReadOnlyCollection<SubscriptionPlanItem> plan,
        CancellationToken cancellationToken)
    {
        try
        {
            var definitions = plan
                .Select(item => item.Definition)
                .DistinctBy(definition => definition.Id)
                .ToArray();
            await _store.UpsertInstrumentsAsync(
                definitions,
                cancellationToken);
            _logger.LogInformation(
                "合约映射已写入数据库：{Count} 个合约。",
                definitions.Length);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                exception,
                "合约映射写入失败，行情采集继续运行。");
        }
    }

    private static string PlanKey(SubscriptionPlanItem item) =>
        $"{item.Contract.ExchangeId}|{item.Contract.InstrumentId}";

    private SessionCalendar[] BuildSessionCalendars(
        IEnumerable<SubscriptionPlanItem> plan) =>
        plan.Select(item => new SessionCalendar(
                item.Definition.TradingSessions,
                ChinaFuturesSessions.TimeZone,
                _tradingCalendar))
            .ToArray();

    private void SetActivePlan(
        IReadOnlyCollection<SubscriptionPlanItem> plan)
    {
        lock (_planLock)
        {
            _activePlan = plan.ToList();
        }
    }

    private IReadOnlyList<SubscriptionPlanItem> GetActivePlanSnapshot()
    {
        lock (_planLock)
        {
            return _activePlan.ToArray();
        }
    }

    private int ActivePlanCount()
    {
        lock (_planLock)
        {
            return _activePlan.Count;
        }
    }

    private SubscriptionPlanItem[] GetArchivePlanSnapshot() =>
        _archivePlan.Values.ToArray();

    private async ValueTask<IReadOnlyList<SubscriptionPlanItem>>
        DiscoverUniversePlanAsync(
            InstrumentCatalog catalog,
            CancellationToken cancellationToken)
    {
        var registry = new UniverseRegistry();
        IReadOnlyList<CtpInstrument> previous = [];
        try
        {
            previous = registry.Load(_options.UniverseRegistryPath);
            _logger.LogInformation(
                "合约宇宙注册表已加载：{Count} 个合约。",
                previous.Count);
        }
        catch (Exception exception) when (
            exception is IOException or JsonException or InvalidDataException)
        {
            _logger.LogWarning(
                exception,
                "合约宇宙注册表读取失败，将按本次全量发现重建。");
        }

        var discovery = new UniverseDiscoveryService(
            _options,
            _logger);
        IReadOnlyList<CtpInstrument> contracts;
        var discoveredSuccessfully = true;
        try
        {
            contracts = await discovery.DiscoverAsync(
                _tradingSession!,
                cancellationToken);
            if (contracts.Count == 0 && previous.Count > 0)
            {
                throw new InvalidDataException(
                    "全市场发现结果为空。");
            }
        }
        catch (Exception exception) when (
            previous.Count > 0 &&
            exception is not OperationCanceledException)
        {
            discoveredSuccessfully = false;
            contracts = previous;
            _logger.LogWarning(
                exception,
                "全市场发现失败，使用上一次注册表的 {Count} 个合约继续启动。",
                previous.Count);
        }

        var diff = UniverseRegistry.Diff(previous, contracts);
        _logger.LogInformation(
            "合约宇宙差异：新增 {Added}，移除 {Removed}，元数据变更 {Changed}。",
            diff.Added,
            diff.Removed,
            diff.MetadataChanged);
        foreach (var change in diff.Changes.Take(50))
        {
            _logger.LogInformation(
                "合约宇宙变更：{Kind} {Exchange}/{Instrument}（{Detail}）。",
                change.Kind,
                change.Contract.ExchangeId,
                change.Contract.InstrumentId,
                change.Detail);
        }

        if (diff.Changes.Count > 50)
        {
            _logger.LogInformation(
                "合约宇宙变更另有 {Count} 条未逐条输出。",
                diff.Changes.Count - 50);
        }

        if (discoveredSuccessfully)
        {
            try
            {
                registry.Save(
                    _options.UniverseRegistryPath,
                    contracts);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(
                    exception,
                    "合约宇宙注册表写入失败，本次运行仍使用内存快照。");
            }
        }

        return new WorkerSubscriptionPlanner(catalog).BuildUniverse(
            contracts,
            _options.MdShards);
    }

    private async ValueTask<CtpInstrument?> QueryContractWithRetryAsync(
        string requested,
        string candidate,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var queryTimeout = new CancellationTokenSource(
                    TimeSpan.FromSeconds(60));
                using var query = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken,
                    queryTimeout.Token);
                var matches = await _tradingSession!.QueryFuturesAsync(
                    query.Token,
                    candidate);
                var match = matches.FirstOrDefault(instrument =>
                    instrument.Expiry.HasValue &&
                    string.Equals(
                        CtpSymbolMapper.CanonicalSymbol(
                            instrument.ExchangeId,
                            instrument.InstrumentId,
                            instrument.Expiry.Value),
                        CtpSymbolMapper.CanonicalSymbol(
                            instrument.ExchangeId,
                            requested,
                            instrument.Expiry.Value),
                        StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    return match;
                }
            }
            catch (OperationCanceledException) when (
                !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "TD 查询合约 {Instrument} 第 {Attempt} 次超时。",
                    candidate,
                    attempt);
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException)
            {
                _logger.LogWarning(
                    exception,
                    "TD 查询合约 {Instrument} 第 {Attempt} 次失败。",
                    candidate,
                    attempt);
            }

            if (attempt < 3)
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(2 * attempt),
                    cancellationToken);
            }
        }

        return null;
    }

    private static DateTimeOffset? FromUtcTicks(long ticks) =>
        ticks == DateTimeOffset.MinValue.Ticks
            ? null
            : new DateTimeOffset(ticks, TimeSpan.Zero);
}
