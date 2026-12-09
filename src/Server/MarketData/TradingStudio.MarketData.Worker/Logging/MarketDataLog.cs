using Microsoft.Extensions.Logging;

namespace TradingStudio.MarketData.Worker;

/// <summary>
/// MarketData 关键事件的 Source Generated 日志。
/// EventId 使用参考规范的 MarketData 3000-3999 区间。
/// </summary>
internal static partial class MarketDataLog
{
    [LoggerMessage(
        EventId = 3201,
        Level = LogLevel.Information,
        Message = "行情分片 {Shard} 已连接（第 {Attempt} 次连接）。")]
    public static partial void ShardConnected(
        ILogger logger,
        int shard,
        int attempt);

    [LoggerMessage(
        EventId = 3202,
        Level = LogLevel.Warning,
        Message = "行情分片 {Shard} 已断开（第 {Attempt} 次连接）：{Reason}")]
    public static partial void ShardDisconnected(
        ILogger logger,
        int shard,
        int attempt,
        string? reason);

    [LoggerMessage(
        EventId = 3203,
        Level = LogLevel.Warning,
        Message = "行情分片 {Shard} 正在重连（第 {Attempt} 次连接）：{Reason}")]
    public static partial void ShardReconnecting(
        ILogger logger,
        int shard,
        int attempt,
        string? reason);

    [LoggerMessage(
        EventId = 3204,
        Level = LogLevel.Information,
        Message = "行情分片 {Shard} 已停止。")]
    public static partial void ShardStopped(
        ILogger logger,
        int shard);

    [LoggerMessage(
        EventId = 3205,
        Level = LogLevel.Information,
        Message = "行情分片 {Shard} 状态：{State}（第 {Attempt} 次连接）。")]
    public static partial void ShardState(
        ILogger logger,
        int shard,
        string state,
        int attempt);

    [LoggerMessage(
        EventId = 3206,
        Level = LogLevel.Information,
        Message = "分片 {Shard} 重连：已重置 {Count} 个合约的累计成交量基线。")]
    public static partial void ReconnectBaselineReset(
        ILogger logger,
        int shard,
        int count);

    [LoggerMessage(
        EventId = 3207,
        Level = LogLevel.Error,
        Message = "TD 登录/合约发现失败：前置 {Front}。{Reason}")]
    public static partial void TradingLoginFailed(
        ILogger logger,
        string front,
        string reason);

    [LoggerMessage(
        EventId = 3208,
        Level = LogLevel.Information,
        Message = "分片 {Shard} 重连完成（累计 {Reconnects} 次）：原因={Reason}，" +
            "合约={Contracts}，断线 {OutageSeconds} 秒。")]
    public static partial void ShardReconnectCompleted(
        ILogger logger,
        int shard,
        int reconnects,
        string reason,
        int contracts,
        double outageSeconds);

    [LoggerMessage(
        EventId = 3209,
        Level = LogLevel.Information,
        Message = "检测到停止标记 {StopFile}，开始优雅停止。")]
    public static partial void StopRequested(
        ILogger logger,
        string stopFile);

    [LoggerMessage(
        EventId = 3301,
        Level = LogLevel.Warning,
        Message = "分片 {Shard} 拒绝行情快照（累计 {Count} 条）：{Reason}")]
    public static partial void SnapshotRejected(
        ILogger logger,
        int shard,
        long count,
        string reason);

    [LoggerMessage(
        EventId = 3901,
        Level = LogLevel.Critical,
        Message = "检测到行情队列丢弃：Raw={RawDropped} 条，分钟线={BarDropped} 条，服务即将退出。")]
    public static partial void QueueDropped(
        ILogger logger,
        long rawDropped,
        long barDropped);

    [LoggerMessage(
        EventId = 3902,
        Level = LogLevel.Critical,
        Message = "Raw 行情写入失败，服务即将退出。")]
    public static partial void RawWriterFailed(
        ILogger logger,
        Exception exception);

    [LoggerMessage(
        EventId = 3903,
        Level = LogLevel.Critical,
        Message = "分钟线写入失败，服务即将退出。")]
    public static partial void BarWriterFailed(
        ILogger logger,
        Exception exception);

    [LoggerMessage(
        EventId = 3904,
        Level = LogLevel.Warning,
        Message = "交易时段内已 {Seconds} 秒未收到任何行情，最后 tick={LastTick}。")]
    public static partial void StaleTick(
        ILogger logger,
        int seconds,
        string lastTick);

    [LoggerMessage(
        EventId = 3905,
        Level = LogLevel.Critical,
        Message = "行情采集服务发生未处理异常，服务即将退出。")]
    public static partial void UnhandledException(
        ILogger logger,
        Exception exception);
}
