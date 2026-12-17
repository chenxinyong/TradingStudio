using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Api;
using TradingStudio.MarketData.Archive.Parquet;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Observability;
using TradingStudio.MarketData.Persistence.DuckDB;
using TradingStudio.MarketData.Worker;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(
    new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });
builder.Host.UseMarketDataSerilog(
    builder.Configuration,
    AppContext.BaseDirectory);
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "MarketDataWorker";
});
builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(60);
    options.BackgroundServiceExceptionBehavior =
        BackgroundServiceExceptionBehavior.StopHost;
});
builder.Services
    .AddOptions<WorkerOptions>()
    .BindConfiguration(WorkerOptions.SectionName)
    .Validate(options =>
        !string.IsNullOrWhiteSpace(options.DatabasePath),
        "MarketData:DatabasePath is required.")
    .Validate(options =>
        !string.IsNullOrWhiteSpace(options.HealthPath),
        "MarketData:HealthPath is required.")
    .Validate(options =>
        options.RawQueueCapacity > 0 &&
        options.BarQueueCapacity > 0 &&
        options.BatchSize > 0 &&
        options.HealthIntervalSeconds > 0 &&
        options.MdShards > 0 &&
        options.MaxConsecutiveRejections > 0 &&
        options.ReconnectInitialMilliseconds > 0 &&
        options.ReconnectMaximumMilliseconds >=
            options.ReconnectInitialMilliseconds,
        "MarketData capacity, batch size, and health interval must be positive.")
    .Validate(options =>
        options.AutoDiscover || options.Instruments.Length > 0,
        "MarketData must configure Instruments or enable AutoDiscover.")
    .Validate(options =>
        !options.AutoDiscover ||
        (options.UniverseRefreshMinutes > 0 &&
         options.ExpiryGraceDays >= 0 &&
         options.MaxInstruments > 0 &&
         options.SubscriptionBatchSize > 0 &&
         !string.IsNullOrWhiteSpace(options.UniverseRegistryPath) &&
         !string.IsNullOrWhiteSpace(options.QualityReportPath)),
        "MarketData AutoDiscover configuration is invalid.")
    .Validate(options =>
        options.SubscriptionTimeoutSeconds > 0,
        "MarketData:SubscriptionTimeoutSeconds must be positive.")
    .Validate(options =>
        options.SubscriptionBatchStaggerMilliseconds >= 0,
        "MarketData:SubscriptionBatchStaggerMilliseconds must be non-negative.")
    .Validate(options =>
        options.SubscriptionBatchIntervalMilliseconds >= 0,
        "MarketData:SubscriptionBatchIntervalMilliseconds must be non-negative.")
    .Validate(options =>
        options.ReconnectStableResetSeconds > 0,
        "MarketData:ReconnectStableResetSeconds must be positive.")
    .Validate(options =>
        options.StaleTickGraceSeconds >= 0,
        "MarketData:StaleTickGraceSeconds must be non-negative.")
    .Validate(options =>
        options.BarStaleGraceSeconds >= 0,
        "MarketData:BarStaleGraceSeconds must be non-negative.")
    .Validate(options =>
        !string.IsNullOrWhiteSpace(options.StopFilePath),
        "MarketData:StopFilePath is required.")
    .Validate(options =>
        TimeOnly.TryParse(options.ArchiveSchedule, out _),
        "MarketData:ArchiveSchedule must be a valid time.");
builder.Services.AddSingleton<WorkerHealth>();
builder.Services.AddSingleton(provider =>
{
    var options = provider
        .GetRequiredService<IOptions<WorkerOptions>>()
        .Value;
    return new DuckDbRawMarketDataStore(
        WorkerOptionsLoader.ResolvePath(
            AppContext.BaseDirectory,
            options.DatabasePath));
});
builder.Services.AddSingleton<IMinuteBarStore>(provider =>
    provider.GetRequiredService<DuckDbRawMarketDataStore>());
builder.Services.AddSingleton<IDerivedBarStore>(provider =>
    provider.GetRequiredService<DuckDbRawMarketDataStore>());
builder.Services.AddSingleton<IInstrumentStore>(provider =>
    provider.GetRequiredService<DuckDbRawMarketDataStore>());
builder.Services.AddSingleton(provider =>
{
    var options = provider
        .GetRequiredService<IOptions<WorkerOptions>>()
        .Value;
    // 外部推送只订阅一次，10,000 条容量足够；内部 Raw/K 线使用各自的队列。
    return new MarketEventHub(10_000);
});
builder.Services.AddSingleton(provider =>
{
    var options = provider
        .GetRequiredService<IOptions<WorkerOptions>>()
        .Value;
    return new ParquetArchive(
        WorkerOptionsLoader.ResolvePath(
            AppContext.BaseDirectory,
            options.ArchivePath));
});
builder.Services.AddMarketDataApi(builder.Configuration);
builder.Services.AddMarketDataObservability(
    builder.Configuration,
    "TradingStudio.MarketData.Worker");
builder.Services.AddHostedService<MarketDataWorker>();

var app = builder.Build();
app.MapMarketDataApi();
app.MapMarketDataObservability();
app.MapGet(
    "/live",
    () => Results.Ok(new
    {
        status = "存活",
        updatedAt = DateTimeOffset.Now
    }));
app.MapGet(
    "/health",
    (WorkerHealth health) =>
    {
        var payload = new
        {
            status = health.IsHealthy ? "健康" : "异常",
            updatedAt = DateTimeOffset.Now
        };
        return health.IsHealthy
            ? Results.Ok(payload)
            : Results.Json(
                payload,
                statusCode: StatusCodes.Status503ServiceUnavailable);
    });
var workerHealth = app.Services.GetRequiredService<WorkerHealth>();
await app.RunAsync();
if (workerHealth.HasFailure)
{
    Environment.ExitCode = 1;
}
