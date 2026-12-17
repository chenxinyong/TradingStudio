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
    public void HealthRequiresFreshTickDuringSession()
    {
        var health = new WorkerHealth();
        health.SetFreshnessPolicy(TimeSpan.FromSeconds(60));
        health.SetExpectedShardCount(1);
        health.SetConnection(new(
            SessionConnectionState.Connected,
            DateTimeOffset.UtcNow));
        health.SetUniverse(10, 10, 10, 0, 0);
        health.SetInSession(true);
        health.SetPipeline(
            10,
            0,
            0,
            DateTimeOffset.UtcNow.AddMinutes(-2),
            null);
        Assert.That(health.IsHealthy, Is.False);

        health.SetPipeline(
            10,
            0,
            0,
            DateTimeOffset.UtcNow,
            null);
        Assert.That(health.IsHealthy, Is.True);

        health.SetInSession(false);
        health.SetPipeline(
            10,
            0,
            0,
            DateTimeOffset.UtcNow.AddMinutes(-2),
            null);
        Assert.That(health.IsHealthy, Is.True);
    }

    [Test]
    public void LateOlderTimestampsDoNotRegressHealthFreshness()
    {
        var now = DateTimeOffset.UtcNow;
        var health = new WorkerHealth();
        health.SetFreshnessPolicy(TimeSpan.FromSeconds(60));
        health.SetBarFreshnessPolicy(TimeSpan.FromSeconds(120));
        health.SetExpectedShardCount(1);
        health.SetConnection(new(
            SessionConnectionState.Connected,
            now));
        health.SetUniverse(10, 10, 10, 0, 0);
        health.SetInSession(true, now.AddMinutes(-10));
        health.SetPipeline(10, 0, 0, now, now, now);
        Assert.That(health.IsHealthy, Is.True);

        health.SetPipeline(
            10,
            0,
            0,
            now.AddMinutes(-5),
            now.AddMinutes(-5),
            now.AddMinutes(-5));
        Assert.That(health.IsHealthy, Is.True);
    }

    [Test]
    public void MonotonicTimestampNeverMovesBackward()
    {
        long value = 100;
        MonotonicTimestamp.UpdateMax(ref value, 200);
        MonotonicTimestamp.UpdateMax(ref value, 150);

        Assert.That(value, Is.EqualTo(200));
    }

    [Test]
    public void HealthRequiresFreshBarDuringSession()
    {
        var health = new WorkerHealth();
        health.SetFreshnessPolicy(TimeSpan.FromSeconds(60));
        health.SetBarFreshnessPolicy(TimeSpan.FromSeconds(120));
        health.SetExpectedShardCount(1);
        health.SetConnection(new(
            SessionConnectionState.Connected,
            DateTimeOffset.UtcNow));
        health.SetUniverse(10, 10, 10, 0, 0);
        health.SetInSession(true, DateTimeOffset.UtcNow.AddMinutes(-10));
        health.SetPipeline(
            10,
            0,
            0,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert.That(health.IsHealthy, Is.False);

        health.SetPipeline(
            10,
            0,
            0,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);
        Assert.That(health.IsHealthy, Is.True);
    }

    [Test]
    public void BarFreshnessMeasuresFromBarEnd()
    {
        var now = DateTimeOffset.UtcNow;
        var health = new WorkerHealth();
        health.SetFreshnessPolicy(TimeSpan.FromSeconds(60));
        health.SetBarFreshnessPolicy(TimeSpan.FromSeconds(120));
        health.SetExpectedShardCount(1);
        health.SetConnection(new(
            SessionConnectionState.Connected,
            now));
        health.SetUniverse(10, 10, 10, 0, 0);
        health.SetInSession(true, now.AddMinutes(-10));

        // 分钟线开始时间约在 2 分钟前：从 Start 计算已超过 120 秒，
        // 但从 End 计算仅约 70 秒，不应在整分钟边界误报 staleBar。
        health.SetPipeline(
            10,
            0,
            0,
            now,
            now.AddMinutes(-2).AddSeconds(-10));
        Assert.That(health.IsHealthy, Is.True);

        var staleHealth = new WorkerHealth();
        staleHealth.SetFreshnessPolicy(TimeSpan.FromSeconds(60));
        staleHealth.SetBarFreshnessPolicy(TimeSpan.FromSeconds(120));
        staleHealth.SetExpectedShardCount(1);
        staleHealth.SetConnection(new(
            SessionConnectionState.Connected,
            now));
        staleHealth.SetUniverse(10, 10, 10, 0, 0);
        staleHealth.SetInSession(true, now.AddMinutes(-10));
        staleHealth.SetPipeline(
            10,
            0,
            0,
            now,
            now.AddMinutes(-4));
        Assert.That(staleHealth.IsHealthy, Is.False);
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
