using TradingStudio.MarketData.Worker;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class StaleTickWarningGateTests
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Offset = TimeSpan.FromHours(8);

    [Test]
    public void SuppressesWarningAtSessionStart()
    {
        var gate = new StaleTickWarningGate();
        var sessionStart = new DateTimeOffset(
            2026,
            12,
            7,
            10,
            30,
            0,
            Offset);
        var previousSessionTick = sessionStart.AddMinutes(-15);

        Assert.That(
            gate.ShouldWarn(
                sessionStart.AddSeconds(1),
                inSession: true,
                previousSessionTick,
                Grace,
                Threshold),
            Is.False);

        Assert.That(
            gate.ShouldWarn(
                sessionStart.AddSeconds(61),
                inSession: true,
                previousSessionTick,
                Grace,
                Threshold),
            Is.True);
    }

    [Test]
    public void DoesNotWarnOutsideSession()
    {
        var gate = new StaleTickWarningGate();
        var now = new DateTimeOffset(
            2026,
            12,
            7,
            12,
            0,
            0,
            Offset);

        Assert.That(
            gate.ShouldWarn(
                now,
                inSession: false,
                now.AddMinutes(-30),
                Grace,
                Threshold),
            Is.False);
    }

    [Test]
    public void DoesNotWarnWhenTickIsRecent()
    {
        var gate = new StaleTickWarningGate();
        var sessionStart = new DateTimeOffset(
            2026,
            12,
            7,
            9,
            0,
            0,
            Offset);
        var now = sessionStart.AddMinutes(5);

        Assert.That(
            gate.ShouldWarn(
                now,
                inSession: true,
                now.AddSeconds(-10),
                Grace,
                Threshold),
            Is.False);
    }

    [Test]
    public void NewSessionAfterBreakGetsFreshGrace()
    {
        var gate = new StaleTickWarningGate();
        var morning = new DateTimeOffset(
            2026,
            12,
            7,
            11,
            30,
            0,
            Offset);
        var afternoon = new DateTimeOffset(
            2026,
            12,
            7,
            13,
            30,
            0,
            Offset);
        var lastTick = morning.AddSeconds(-1);

        Assert.That(
            gate.ShouldWarn(
                morning.AddSeconds(1),
                inSession: false,
                lastTick,
                Grace,
                Threshold),
            Is.False);
        Assert.That(
            gate.ShouldWarn(
                afternoon.AddSeconds(1),
                inSession: true,
                lastTick,
                Grace,
                Threshold),
            Is.False);
        Assert.That(
            gate.ShouldWarn(
                afternoon.AddSeconds(61),
                inSession: true,
                lastTick,
                Grace,
                Threshold),
            Is.True);
    }
}
