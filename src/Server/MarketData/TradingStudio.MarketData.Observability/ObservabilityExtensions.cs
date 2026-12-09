using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Events;
using Serilog.Filters;

namespace TradingStudio.MarketData.Observability;

public static class ObservabilityExtensions
{
    private const string OutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{LevelZh}] " +
        "[{Application}/{Module}] event={EventIdCode} trace={TraceId} " +
        "span={SpanId} {SourceContext}: {Message:lj}{NewLine}{Exception}";

    public static IHostBuilder UseMarketDataSerilog(
        this IHostBuilder host,
        IConfiguration configuration,
        string contentRoot)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRoot);
        var options = configuration
            .GetSection("Serilog")
            .Get<SerilogOptions>() ?? new SerilogOptions();
        var directory = Path.IsPathRooted(options.Path)
            ? options.Path
            : Path.GetFullPath(Path.Combine(contentRoot, options.Path));
        Serilog.Debugging.SelfLog.Enable(Console.Error);
        host.UseSerilog((_, _, loggerConfiguration) =>
        {
            loggerConfiguration
                .MinimumLevel.Is(options.MinimumLevel.Default)
                .Enrich.FromLogContext()
                .Enrich.WithMachineName()
                .Enrich.WithThreadId()
                .Enrich.With(new ChineseLevelEnricher())
                .Enrich.With(new ModuleEnricher())
                .Enrich.With(new ActivityTraceEnricher())
                .Enrich.With(new EventIdEnricher());
            foreach (var overrideEntry in options.MinimumLevel.Override)
            {
                loggerConfiguration.MinimumLevel.Override(
                    overrideEntry.Key,
                    overrideEntry.Value);
            }

            foreach (var property in options.Properties)
            {
                loggerConfiguration.Enrich.WithProperty(
                    property.Key,
                    property.Value);
            }

            if (!options.Properties.ContainsKey("Application"))
            {
                loggerConfiguration.Enrich.WithProperty(
                    "Application",
                    "MarketData");
            }

            if (!options.Properties.ContainsKey("Environment"))
            {
                loggerConfiguration.Enrich.WithProperty(
                    "Environment",
                    "Production");
            }

            loggerConfiguration.WriteTo.Async(
                asyncSinks =>
                {
                    asyncSinks.Console(outputTemplate: OutputTemplate);
                    asyncSinks.Logger(subLogger => AddFile(
                        subLogger.Filter.ByIncludingOnly(
                            logEvent => ModuleEnricher.GetModule(logEvent) ==
                                "MarketData"),
                        "marketdata",
                        "marketdata-.log"));
                    asyncSinks.Logger(subLogger => AddFile(
                        subLogger.Filter.ByIncludingOnly(
                            logEvent => ModuleEnricher.GetModule(logEvent) ==
                                "CTP"),
                        "ctp",
                        "ctp-.log"));
                    asyncSinks.Logger(subLogger => AddFile(
                        subLogger.Filter.ByIncludingOnly(
                            logEvent => logEvent.Level >=
                                LogEventLevel.Warning),
                        "system",
                        "system-.log"));
                    asyncSinks.Logger(subLogger => AddFile(
                        subLogger.Filter.ByIncludingOnly(
                            logEvent => logEvent.Level >=
                                LogEventLevel.Error),
                        "system",
                        "system-error-.log"));
                },
                blockWhenFull: false);

            LoggerConfiguration AddFile(
                LoggerConfiguration configuration,
                string subdirectory,
                string fileName) =>
                configuration.WriteTo.File(
                    path: Path.Combine(directory, subdirectory, fileName),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: options.RetentionDays,
                    fileSizeLimitBytes: options.FileSizeLimitBytes,
                    rollOnFileSizeLimit: true,
                    shared: true,
                    flushToDiskInterval: TimeSpan.FromSeconds(1),
                    encoding: new UTF8Encoding(false),
                    outputTemplate: OutputTemplate);
        });
        return host;
    }

    public static IServiceCollection AddMarketDataObservability(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        var options = configuration
            .GetSection("Observability")
            .Get<ObservabilityOptions>() ?? new ObservabilityOptions();
        services.AddSingleton(options);
        services.AddSingleton<MarketDataMetrics>();
        if (!options.Enabled)
        {
            return services;
        }

        var version = typeof(MarketDataMetrics).Assembly
            .GetName().Version?.ToString() ?? "1.0.0";
        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(serviceName, serviceVersion: version)
                .AddAttributes(
                [
                    new KeyValuePair<string, object>(
                        "deployment.environment",
                        options.Environment)
                ]))
            .WithMetrics(metrics =>
            {
                metrics.AddMeter(MarketDataMetrics.MeterName)
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddPrometheusExporter();
                if (!string.IsNullOrWhiteSpace(options.OtlpEndpoint))
                {
                    metrics.AddOtlpExporter(exporter =>
                    {
                        exporter.Endpoint = new Uri(options.OtlpEndpoint);
                        exporter.Protocol = OtlpExportProtocol.Grpc;
                    });
                }
            })
            .WithTracing(tracing =>
            {
                tracing.AddSource(MarketDataDiagnostics.SourceName)
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation();
                if (!string.IsNullOrWhiteSpace(options.OtlpEndpoint))
                {
                    tracing.AddOtlpExporter(exporter =>
                    {
                        exporter.Endpoint = new Uri(options.OtlpEndpoint);
                        exporter.Protocol = OtlpExportProtocol.Grpc;
                    });
                }
            });
        return services;
    }

    public static WebApplication MapMarketDataObservability(
        this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var options = app.Services
            .GetRequiredService<ObservabilityOptions>();
        if (options.Enabled)
        {
            app.MapPrometheusScrapingEndpoint("/metrics");
        }

        return app;
    }
}
