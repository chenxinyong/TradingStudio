using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Api;
using TradingStudio.MarketData.Archive.Parquet;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Observability;
using TradingStudio.MarketData.Persistence.DuckDB;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile(
    "appsettings.Api.json",
    optional: true,
    reloadOnChange: false);
builder.Host.UseMarketDataSerilog(
    builder.Configuration,
    AppContext.BaseDirectory);
builder.Services.Configure<ApiOptions>(
    builder.Configuration.GetSection(ApiOptions.SectionName));
builder.Services.AddSingleton<MarketEventHub>();
builder.Services.AddSingleton<DuckDbRawMarketDataStore>(provider =>
{
    var options = provider
        .GetRequiredService<IOptions<ApiOptions>>()
        .Value;
    return new DuckDbRawMarketDataStore(options.DatabasePath);
});
builder.Services.AddSingleton<IMinuteBarStore>(provider =>
    provider.GetRequiredService<DuckDbRawMarketDataStore>());
builder.Services.AddSingleton<IDerivedBarStore>(provider =>
    provider.GetRequiredService<DuckDbRawMarketDataStore>());
builder.Services.AddSingleton<IInstrumentStore>(provider =>
    provider.GetRequiredService<DuckDbRawMarketDataStore>());
builder.Services.AddSingleton<ParquetArchive>(provider =>
{
    var options = provider
        .GetRequiredService<IOptions<ApiOptions>>()
        .Value;
    return new ParquetArchive(options.ArchivePath);
});
builder.Services.AddMarketDataApi(builder.Configuration);
builder.Services.AddMarketDataObservability(
    builder.Configuration,
    "TradingStudio.MarketData.Api");

var app = builder.Build();
app.MapMarketDataApi();
app.MapMarketDataObservability();
app.MapGet(
    "/health",
    () => Results.Ok(new
    {
        status = "健康",
        updatedAt = DateTimeOffset.Now
    }));
app.Logger.LogInformation("行情查询 API 已启动。");
await app.RunAsync();
