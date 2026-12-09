namespace TradingStudio.MarketData.Worker;

/// <summary>
/// 只有交易节开始并经过宽限期后，才允许触发全局无行情告警。
/// 这样休市边界不会把上一交易节的最后 Tick 误判为异常。
/// </summary>
internal sealed class StaleTickWarningGate
{
    private DateTimeOffset _sessionStartedAt = DateTimeOffset.MinValue;
    private bool _inSession;

    public bool ShouldWarn(
        DateTimeOffset now,
        bool inSession,
        DateTimeOffset? lastTick,
        TimeSpan grace,
        TimeSpan threshold)
    {
        if (inSession && !_inSession)
        {
            _sessionStartedAt = now;
        }

        _inSession = inSession;
        return inSession &&
            lastTick.HasValue &&
            now - _sessionStartedAt >= grace &&
            now - lastTick.Value > threshold;
    }
}
