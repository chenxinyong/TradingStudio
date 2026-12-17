namespace TradingStudio.MarketData.Core;

/// <summary>
/// 单调时间戳更新工具。用于全局健康时间戳，避免晚到的旧事件把时间回退。
/// </summary>
public static class MonotonicTimestamp
{
    public static void UpdateMax(ref long target, long candidate)
    {
        while (true)
        {
            var current = Interlocked.Read(ref target);
            if (candidate <= current)
            {
                return;
            }

            if (Interlocked.CompareExchange(
                    ref target,
                    candidate,
                    current) == current)
            {
                return;
            }
        }
    }
}
