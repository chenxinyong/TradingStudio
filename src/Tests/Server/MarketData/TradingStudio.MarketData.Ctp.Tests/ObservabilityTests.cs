using System.Diagnostics;
using TradingStudio.MarketData.Observability;
using TradingStudio.MarketData.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class ObservabilityTests
{
    [Test]
    public void RegistersMetricsWhenObservabilityIsDisabled()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:Enabled"] = "false"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddMarketDataObservability(
            configuration,
            "TradingStudio.MarketData.Tests");
        using var provider = services.BuildServiceProvider();

        Assert.That(
            provider.GetRequiredService<MarketDataMetrics>(),
            Is.Not.Null);
    }

    [Test]
    public void ChineseLevelEnricherMapsLevels()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                ChineseLevelEnricher.LevelName(LogEventLevel.Information),
                Is.EqualTo("信息"));
            Assert.That(
                ChineseLevelEnricher.LevelName(LogEventLevel.Warning),
                Is.EqualTo("警告"));
            Assert.That(
                ChineseLevelEnricher.LevelName(LogEventLevel.Error),
                Is.EqualTo("错误"));
            Assert.That(
                ChineseLevelEnricher.LevelName(LogEventLevel.Fatal),
                Is.EqualTo("严重"));
        });
    }

    [TestCase("TradingStudio.MarketData.Worker.MarketDataWorker", "MarketData")]
    [TestCase("TradingStudio.MarketData.Adapters.Ctp.FtdcMdSession", "CTP")]
    [TestCase("TradingStudio.MarketData.Observability.ObservabilityExtensions", "System")]
    [TestCase("Microsoft.AspNetCore.Hosting", "System")]
    [TestCase("Some.Other.Service", "Application")]
    public void ModuleEnricherMapsSourceContext(string source, string expected)
    {
        var logEvent = CreateLogEvent(source);

        new ModuleEnricher().Enrich(logEvent, new PropertyFactory());

        Assert.That(ModuleEnricher.GetModule(logEvent), Is.EqualTo(expected));
    }

    [Test]
    public void ActivityTraceEnricherAddsTraceAndSpan()
    {
        using var activity = new Activity("test").Start();
        var logEvent = CreateLogEvent("TradingStudio.MarketData.Worker.Tests");

        new ActivityTraceEnricher().Enrich(logEvent, new PropertyFactory());

        Assert.Multiple(() =>
        {
            Assert.That(
                logEvent.Properties["TraceId"].ToString().Trim('"'),
                Is.EqualTo(activity.TraceId.ToString()));
            Assert.That(
                logEvent.Properties["SpanId"].ToString().Trim('"'),
                Is.EqualTo(activity.SpanId.ToString()));
        });
    }

    [Test]
    public async Task SerilogWritesChineseRoutedLogFiles()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Observability.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Serilog:Path"] = directory,
                    ["Serilog:RetentionDays"] = "1",
                    ["Serilog:MinimumLevel:Default"] = "Information",
                    ["Serilog:Properties:Application"] = "TradingStudio.MarketData.Tests",
                    ["Serilog:Properties:Environment"] = "Test"
                })
                .Build();
            using (var host = new HostBuilder()
                .UseMarketDataSerilog(configuration, directory)
                .Build())
            {
                await host.StartAsync();
                var logger = host.Services
                    .GetRequiredService<ILoggerFactory>()
                    .CreateLogger("TradingStudio.MarketData.Worker.Tests");
                logger.LogInformation(
                    "行情采集启动，合约={Instrument}。",
                    "rb2612");
                logger.LogError("测试错误。");
                MarketDataLog.SnapshotRejected(
                    logger,
                    0,
                    1,
                    "测试拒绝");
                await host.StopAsync();
            }

            var marketDataFiles = Directory.GetFiles(
                Path.Combine(directory, "marketdata"),
                "marketdata-*.log");
            var errorFiles = Directory.GetFiles(
                Path.Combine(directory, "system"),
                "system-error-*.log");
            Assert.That(marketDataFiles, Has.Length.EqualTo(1));
            Assert.That(errorFiles, Has.Length.EqualTo(1));

            var marketDataText = File.ReadAllText(marketDataFiles[0]);
            var errorText = File.ReadAllText(errorFiles[0]);
            Assert.Multiple(() =>
            {
                Assert.That(marketDataText, Does.Contain("[信息]"));
                Assert.That(marketDataText, Does.Contain("行情采集启动"));
                Assert.That(marketDataText, Does.Contain("rb2612"));
                Assert.That(
                    marketDataText,
                    Does.Contain("[TradingStudio.MarketData.Tests/MarketData]"));
                Assert.That(
                    marketDataText,
                    Does.Contain("event=3301"));
                Assert.That(errorText, Does.Contain("[错误]"));
                Assert.That(errorText, Does.Contain("测试错误"));
            });
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static LogEvent CreateLogEvent(string source)
    {
        var logEvent = new LogEvent(
            DateTimeOffset.Now,
            LogEventLevel.Information,
            null,
            new MessageTemplateParser().Parse("test"),
            []);
        logEvent.AddPropertyIfAbsent(new LogEventProperty(
            "SourceContext",
            new ScalarValue(source)));
        return logEvent;
    }

    private sealed class PropertyFactory : ILogEventPropertyFactory
    {
        public LogEventProperty CreateProperty(
            string name,
            object? value,
            bool destructureObjects = false) =>
            new(name, new ScalarValue(value));
    }
}
