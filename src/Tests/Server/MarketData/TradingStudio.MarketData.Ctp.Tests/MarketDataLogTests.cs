using TradingStudio.MarketData.Worker;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class MarketDataLogTests
{
    [Test]
    public void SnapshotRejectedUsesStableEventId()
    {
        var logger = new CapturingLogger();

        MarketDataLog.SnapshotRejected(logger, 2, 100, "测试原因");

        Assert.That(logger.Entries, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(logger.Entries[0].EventId.Id, Is.EqualTo(3301));
            Assert.That(
                logger.Entries[0].Level,
                Is.EqualTo(LogLevel.Warning));
            Assert.That(logger.Entries[0].Message, Does.Contain("分片 2"));
            Assert.That(
                logger.Entries[0].Message,
                Does.Contain("测试原因"));
        });
    }

    [Test]
    public void TradingLoginFailedUsesStableEventId()
    {
        var logger = new CapturingLogger();

        MarketDataLog.TradingLoginFailed(
            logger,
            "tcp://182.254.243.31:40001",
            "TD 登录超时（60 秒）");

        Assert.That(logger.Entries, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(logger.Entries[0].EventId.Id, Is.EqualTo(3207));
            Assert.That(logger.Entries[0].Level, Is.EqualTo(LogLevel.Error));
            Assert.That(
                logger.Entries[0].Message,
                Does.Contain("40001"));
            Assert.That(
                logger.Entries[0].Message,
                Does.Contain("TD 登录超时"));
        });
    }

    [Test]
    public void ShardConnectedUsesStableEventId()
    {
        var logger = new CapturingLogger();

        MarketDataLog.ShardConnected(logger, 0, 1);

        Assert.That(logger.Entries, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(logger.Entries[0].EventId.Id, Is.EqualTo(3201));
            Assert.That(
                logger.Entries[0].Level,
                Is.EqualTo(LogLevel.Information));
            Assert.That(
                logger.Entries[0].Message,
                Does.Contain("第 1 次连接"));
        });
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(EventId EventId, LogLevel Level, string Message)>
            Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((
                eventId,
                logLevel,
                formatter(state, exception)));
    }
}
