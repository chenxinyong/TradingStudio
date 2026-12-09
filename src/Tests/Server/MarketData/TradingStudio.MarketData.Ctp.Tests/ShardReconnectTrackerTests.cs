using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Worker;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class ShardReconnectTrackerTests
{
    private static readonly DateTimeOffset Start =
        new(2026, 12, 8, 9, 30, 0, TimeSpan.FromHours(8));

    [Test]
    public void InitialConnectionDoesNotReportReconnect()
    {
        var tracker = new ShardReconnectTracker();

        var summary = tracker.Observe(
            1,
            new ConnectionStateChanged(
                SessionConnectionState.Connected,
                Start),
            100);

        Assert.That(summary, Is.Null);
    }

    [Test]
    public void ReportsOutageAndReconnectCountAfterRecovery()
    {
        var tracker = new ShardReconnectTracker();
        tracker.Observe(
            1,
            new ConnectionStateChanged(SessionConnectionState.Connected, Start),
            100);

        tracker.Observe(
            1,
            new ConnectionStateChanged(
                SessionConnectionState.Disconnected,
                Start.AddSeconds(10),
                "reason=8193",
                1));
        var summary = tracker.Observe(
            1,
            new ConnectionStateChanged(
                SessionConnectionState.Connected,
                Start.AddSeconds(13),
                Attempt: 1),
            100);

        Assert.Multiple(() =>
        {
            Assert.That(summary, Is.Not.Null);
            Assert.That(summary!.Shard, Is.EqualTo(1));
            Assert.That(summary.Reason, Is.EqualTo("reason=8193"));
            Assert.That(summary.Contracts, Is.EqualTo(100));
            Assert.That(
                summary.Outage,
                Is.EqualTo(TimeSpan.FromSeconds(3)));
            Assert.That(summary.ReconnectCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void ReconnectingEventStartsOutageWhenDisconnectWasMissed()
    {
        var tracker = new ShardReconnectTracker();

        tracker.Observe(
            2,
            new ConnectionStateChanged(
                SessionConnectionState.Reconnecting,
                Start,
                "连接中断",
                2));
        var summary = tracker.Observe(
            2,
            new ConnectionStateChanged(
                SessionConnectionState.Connected,
                Start.AddSeconds(5)),
            50);

        Assert.That(summary, Is.Not.Null);
        Assert.That(summary!.Reason, Is.EqualTo("连接中断"));
        Assert.That(
            summary.Outage,
            Is.EqualTo(TimeSpan.FromSeconds(5)));
    }

    [Test]
    public void CountsMultipleRecoveriesPerShard()
    {
        var tracker = new ShardReconnectTracker();
        for (var index = 0; index < 2; index++)
        {
            tracker.Observe(
                3,
                new ConnectionStateChanged(
                    SessionConnectionState.Disconnected,
                    Start.AddMinutes(index * 2),
                    "断开"));
            tracker.Observe(
                3,
                new ConnectionStateChanged(
                    SessionConnectionState.Connected,
                    Start.AddMinutes(index * 2).AddSeconds(1)),
                20);
        }

        var summary = tracker.Observe(
            3,
            new ConnectionStateChanged(
                SessionConnectionState.Disconnected,
                Start.AddMinutes(5),
                "再次断开"));
        Assert.That(summary, Is.Null);
        var recovered = tracker.Observe(
            3,
            new ConnectionStateChanged(
                SessionConnectionState.Connected,
                Start.AddMinutes(5).AddSeconds(2)),
            20);

        Assert.That(recovered, Is.Not.Null);
        Assert.That(recovered!.ReconnectCount, Is.EqualTo(3));
    }

    [Test]
    public void StoppedResetsPendingOutage()
    {
        var tracker = new ShardReconnectTracker();
        tracker.Observe(
            4,
            new ConnectionStateChanged(
                SessionConnectionState.Disconnected,
                Start,
                "断开"));
        tracker.Observe(
            4,
            new ConnectionStateChanged(
                SessionConnectionState.Stopped,
                Start.AddSeconds(1)));

        var summary = tracker.Observe(
            4,
            new ConnectionStateChanged(
                SessionConnectionState.Connected,
                Start.AddSeconds(2)),
            10);

        Assert.That(summary, Is.Null);
    }
}
