using System.Text.Json.Serialization;
using TradingStudio.MarketData.Api.Hubs;
using TradingStudio.MarketData.Api.Push;
using TradingStudio.MarketData.Api.Security;
using TradingStudio.MarketData.Consumer;
using TradingStudio.MarketData.Persistence.DuckDB;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Configuration;

namespace TradingStudio.MarketData.Api;

public static class MarketDataApiExtensions
{
    public static IServiceCollection AddMarketDataApi(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOpenApi();
        services.AddValidation();
        services.AddProblemDetails();
        services.AddExceptionHandler<Middleware.ApiExceptionHandler>();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(
                new JsonStringEnumConverter()));
        services.AddOptions<ApiKeyOptions>()
            .Bind(configuration.GetSection(ApiKeyOptions.SectionName))
            .Validate(
                options => !options.Enabled ||
                    (options.Keys.Length > 0 &&
                     options.Keys.All(key =>
                         !string.IsNullOrWhiteSpace(key.Hash))),
                "ApiKey.Enabled=true requires at least one hashed key.")
            .ValidateOnStart();
        services.AddAuthentication(ApiKeyAuthenticationDefaults.Scheme)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
                ApiKeyAuthenticationDefaults.Scheme,
                _ => { });
        services.AddAuthorization(options =>
        {
            options.AddPolicy(
                ApiKeyPolicies.Read,
                policy => policy
                    .RequireAuthenticatedUser()
                    .RequireClaim("scope", ApiKeyPolicies.ReadScope));
            options.AddPolicy(
                ApiKeyPolicies.Stream,
                policy => policy
                    .RequireAuthenticatedUser()
                    .RequireClaim("scope", ApiKeyPolicies.StreamScope));
        });
        services.AddOptions<MarketPushOptions>()
            .Bind(configuration.GetSection(MarketPushOptions.SectionName))
            .Validate(
                options => options.FlushTickMilliseconds is >= 10 and <= 1000,
                "MarketPush:FlushTickMilliseconds must be between 10 and 1000.")
            .Validate(
                options => options.LatestBatchIntervalMilliseconds >=
                    options.FlushTickMilliseconds,
                "MarketPush:LatestBatchIntervalMilliseconds must not be less than FlushTickMilliseconds.")
            .Validate(
                options => options.RawBatchIntervalMilliseconds >=
                    options.FlushTickMilliseconds,
                "MarketPush:RawBatchIntervalMilliseconds must not be less than FlushTickMilliseconds.")
            .Validate(
                options => options.MaxBatchSize is >= 1 and <= 512,
                "MarketPush:MaxBatchSize must be between 1 and 512.")
            .Validate(
                options => options.OutboundQueueBatches is >= 1 and <= 128,
                "MarketPush:OutboundQueueBatches must be between 1 and 128.")
            .Validate(
                options => options.MaxInstrumentsPerSubscription is >= 1 and <= 2000,
                "MarketPush:MaxInstrumentsPerSubscription must be between 1 and 2000.")
            .Validate(
                options => options.MaxRawQueueLength >= options.MaxBatchSize,
                "MarketPush:MaxRawQueueLength must be at least MaxBatchSize.")
            .Validate(
                options => options.SnapshotMergeWindowMilliseconds is >= 1 and <= 200,
                "MarketPush:SnapshotMergeWindowMilliseconds must be between 1 and 200.")
            .ValidateOnStart();
        services.AddSignalR()
            .AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions.Converters.Add(
                    new JsonStringEnumConverter());
                options.PayloadSerializerOptions.DefaultIgnoreCondition =
                    JsonIgnoreCondition.WhenWritingNull;
            });
        services.AddSingleton<IMarketDataConsumer, InProcessMarketDataConsumer>();
        services.AddSingleton<MarketPushService>();
        services.AddHostedService(provider =>
            provider.GetRequiredService<MarketPushService>());
        services.AddScoped<IMarketDataQueryService, MarketDataQueryService>();
        services.AddScoped<IMarketDataArchiveService, MarketDataArchiveService>();
        services.AddOptions<HistoricalApiOptions>()
            .Bind(configuration.GetSection(HistoricalApiOptions.SectionName))
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.LakeRoot),
                "MarketDataApi:LakeRoot is required.")
            .Validate(
                options =>
                    options.DefaultTickPageSize > 0 &&
                    options.MaxTickPageSize >= options.DefaultTickPageSize &&
                    options.MaxDepthFiveRangeDays > 0 &&
                    options.MaxTickRangeDays > 0 &&
                    options.MaxBarsRangeDays > 0 &&
                    options.MaxBarCount > 0 &&
                    !string.IsNullOrWhiteSpace(options.CalendarPath) &&
                    options.MaxCalendarRangeDays > 0 &&
                    options.MaxInstrumentsPerLatest > 0 &&
                    options.MaxInstrumentsPerStream > 0 &&
                    options.QueryTimeoutSeconds > 0,
                "MarketDataApi limits, CalendarPath, and timeout must be valid.")
            .ValidateOnStart();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<MarketCalendarProvider>();
        services.AddSingleton<DuckDbHistoricalLakeQueryStore>();
        services.AddSingleton<
            IHistoricalMarketDataQueryService,
            HistoricalMarketDataQueryService>();
        services.AddSingleton<ILatestMarketDataService, LatestMarketDataService>();
        return services;
    }

    public static WebApplication MapMarketDataApi(
        this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOpenApi();
        app.MapMarketDataEndpoints();
        app.MapMarketDataV1Endpoints();
        var transportSetting = app.Configuration["MarketPush:Transports"];
        var transports = Enum.TryParse<HttpTransportType>(
            transportSetting,
            ignoreCase: true,
            out var parsed)
            ? parsed
            : HttpTransportType.WebSockets;
        app.MapHub<MarketDataHub>("/hub/marketdata", options =>
        {
            options.Transports = transports;
        });
        return app;
    }
}
