namespace TradingStudio.MarketData.Worker;

public sealed class WorkerOptions
{
    public const string SectionName = "MarketData";

    public required string DatabasePath { get; set; }

    public required string HealthPath { get; set; }

    public string ArchivePath { get; set; } = "archive";

    public string? BrokerId { get; set; }

    public string? UserId { get; set; }

    public string? Password { get; set; }

    public string? AppId { get; set; }

    public string? AuthCode { get; set; }

    public string? MdFront { get; set; }

    /// <summary>
    /// 可选行情前置池。配置多个前置时按分片轮转，重连时切换到下一个前置。
    /// </summary>
    public string[] MdFronts { get; set; } = [];

    public string? TdFront { get; set; }

    public string? ContractCachePath { get; set; }

    public bool AllowContractCacheFallback { get; set; } = true;

    public string[] Instruments { get; set; } = [];

    public bool AutoDiscover { get; set; }

    public string[] AutoDiscoverExchanges { get; set; } = [];

    public int UniverseRefreshMinutes { get; set; } = 30;

    public int ExpiryGraceDays { get; set; } = 1;

    public int MaxInstruments { get; set; } = 2000;

    public int SubscriptionBatchSize { get; set; } = 100;

    /// <summary>
    /// 每批订阅等待 CTP 确认的超时秒数，而不是所有批次共用一个超时。
    /// </summary>
    public int SubscriptionTimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// 分片启动错峰间隔，毫秒。全市场多分片时避免同时冲击前置。
    /// </summary>
    public int SubscriptionBatchStaggerMilliseconds { get; set; }

    /// <summary>
    /// 同一分片内订阅批次之间的间隔，毫秒。重连恢复时降低前置瞬时压力。
    /// </summary>
    public int SubscriptionBatchIntervalMilliseconds { get; set; } = 200;

    public int MaxConsecutiveRejections { get; set; } = 100;

    public string UniverseRegistryPath { get; set; } =
        "data/universes/futures.json";

    public string QualityReportPath { get; set; } = "quality";

    /// <summary>
    /// 优雅停止标记文件。外部脚本创建该文件后，Worker 完成队列排空再退出。
    /// </summary>
    public string StopFilePath { get; set; } = "data/worker.stop";

    public string TradingCalendarPath { get; set; } = "data/calendars";

    public int MdShards { get; set; } = 1;

    public int RawQueueCapacity { get; set; } = 100_000;

    public int BarQueueCapacity { get; set; } = 10_000;

    public int BatchSize { get; set; } = 2_000;

    /// <summary>
    /// 是否在分钟线写入后立即重建派生线。全市场高负载时应关闭，
    /// 收盘后或按需重建。
    /// </summary>
    public bool LiveDerivedRebuild { get; set; } = false;

    public int HealthIntervalSeconds { get; set; } = 5;

    /// <summary>
    /// 交易节开始后的无行情告警宽限秒数，避免休市边界误报。
    /// </summary>
    public int StaleTickGraceSeconds { get; set; } = 120;

    /// <summary>
    /// 交易时段内分钟线允许落后的秒数，超过后健康状态标记 staleBar。
    /// 以分钟线结束时间（开始时间 + 1 分钟）计时，默认 120 秒。
    /// </summary>
    public int BarStaleGraceSeconds { get; set; } = 120;

    public int ReconnectInitialMilliseconds { get; set; } = 2_000;

    public int ReconnectMaximumMilliseconds { get; set; } = 60_000;

    /// <summary>
    /// 连接稳定运行多少秒后，下一次断线才重置指数退避。
    /// </summary>
    public int ReconnectStableResetSeconds { get; set; } = 60;

    public string ArchiveSchedule { get; set; } = "00:30";

    public bool ValidateCtpSecrets { get; set; } = true;
}
