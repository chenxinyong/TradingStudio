using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Aggregation;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Worker;
using NUnit.Framework;
using System.Text.Json;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class WorkerResilienceTests
{
    [Test]
    public void ResetAfterDisconnectDoesNotCountGapVolume()
    {
        var catalog = new InstrumentCatalog();
        var key = new InstrumentKey(
            "CN",
            "SHFE",
            "RB",
            "RB2701",
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, 1, 15));
        var id = InstrumentIdFactory.Create(key);
        catalog.AddOrUpdate(new InstrumentDefinition(
            id,
            key,
            1m,
            10m,
            1,
            null,
            null,
            ChinaFuturesSessions.CreateSessions("SHFE", "RB")));
        var aggregator = new MinuteBarAggregator(catalog);
        aggregator.TryProcess(Trade(id, 1, "09:00:00", 1_000), out _);
        aggregator.ResetCumulativeBaseline(id);
        aggregator.TryProcess(Trade(id, 2, "09:00:30", 2_000), out _);

        var bar = aggregator.Flush().Single();
        Assert.That(bar.Volume, Is.Zero);
        Assert.That(bar.HasGap, Is.True);
    }

    [Test]
    public async Task WritesAtomicHealthSnapshot()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Health.Tests",
            Guid.NewGuid().ToString("N"),
            "health.json");
        var health = new WorkerHealth();
        health.SetConnection(new(
            SessionConnectionState.Connected,
            DateTimeOffset.UtcNow));
        health.SetPersistence(42, 42, 0);

        await health.WriteAsync(path, CancellationToken.None);

        Assert.That(File.Exists(path), Is.True);
        var json = await File.ReadAllTextAsync(path);
        Assert.That(json, Does.Contain("\"healthy\":true"));
        Assert.That(json, Does.Contain("\"checkpoint\":42"));
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
    }

    [Test]
    public void ReportsFailureForProcessExitCode()
    {
        var health = new WorkerHealth();

        Assert.That(health.HasFailure, Is.False);
        health.SetFailure(new InvalidOperationException("fatal"));
        Assert.That(health.HasFailure, Is.True);
    }

    [Test]
    public void HealthTracksSubscriptionCompleteness()
    {
        var health = new WorkerHealth();
        health.SetExpectedShardCount(1);
        health.SetConnection(new(
            SessionConnectionState.Connected,
            DateTimeOffset.UtcNow));
        health.SetUniverse(10, 9, 9, 0, 1);
        Assert.That(health.IsHealthy, Is.False);

        health.SetUniverse(10, 10, 10, 0, 0);
        Assert.That(health.IsHealthy, Is.True);
    }

    [Test]
    public async Task AllConfiguredShardsMustBeConnected()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Health.Tests",
            Guid.NewGuid().ToString("N"),
            "health.json");
        var health = new WorkerHealth();
        health.SetExpectedShardCount(2);
        health.SetConnection(
            0,
            new(SessionConnectionState.Connected, DateTimeOffset.UtcNow));
        health.SetConnection(
            1,
            new(SessionConnectionState.Disconnected, DateTimeOffset.UtcNow));

        await health.WriteAsync(path, CancellationToken.None);
        using var document = JsonDocument.Parse(
            await File.ReadAllTextAsync(path));

        Assert.That(
            document.RootElement.GetProperty("healthy").GetBoolean(),
            Is.False);
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
    }

    private static MarketDataEnvelope Trade(
        InstrumentId instrument,
        long sequence,
        string time,
        long cumulativeVolume)
    {
        var timestamp = DateTimeOffset.Parse(
            $"2026-12-03T{time}+08:00",
            System.Globalization.CultureInfo.InvariantCulture);
        return new MarketDataEnvelope(
            new MarketEventHeader(
                instrument,
                timestamp,
                timestamp.ToUniversalTime(),
                sequence,
                MarketEventKind.Trade,
                "test",
                DataQuality.Complete),
            new TradeEvent(
                100 + sequence,
                0,
                cumulativeVolume,
                cumulativeVolume * 100m,
                TradeDirection.Unknown));
    }
}
