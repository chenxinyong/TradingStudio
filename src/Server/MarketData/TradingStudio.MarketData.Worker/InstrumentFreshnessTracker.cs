using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Worker;

public sealed record InstrumentFreshnessSummary(
    int Total,
    int Receiving,
    int Stale,
    int Missing,
    double MaxEventLagSeconds);

/// <summary>
/// 每个合约最后一条行情的时间。热路径只做一次只读字典查找和数组写入，
/// 不分配对象；订阅集合变化时整体替换不可变快照。
/// </summary>
public sealed class InstrumentFreshnessTracker
{
    private readonly object _gate = new();
    private volatile Snapshot _snapshot = new(
        new Dictionary<InstrumentId, int>(),
        [],
        []);

    public void UpdatePlan(IEnumerable<SubscriptionPlanItem> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        lock (_gate)
        {
            var items = plan.ToArray();
            var index = new Dictionary<InstrumentId, int>(items.Length);
            var exchangeTicks = new long[items.Length];
            var receiveTicks = new long[items.Length];
            var previous = _snapshot;
            for (var position = 0; position < items.Length; position++)
            {
                var instrument = items[position].Definition.Id;
                index[instrument] = position;
                if (previous.Index.TryGetValue(instrument, out var oldPosition))
                {
                    exchangeTicks[position] =
                        Interlocked.Read(ref previous.ExchangeTicks[oldPosition]);
                    receiveTicks[position] =
                        Interlocked.Read(ref previous.ReceiveTicks[oldPosition]);
                }
            }

            _snapshot = new Snapshot(index, exchangeTicks, receiveTicks);
        }
    }

    public void Mark(
        InstrumentId instrument,
        DateTimeOffset exchangeTime,
        DateTimeOffset receiveTime)
    {
        var snapshot = _snapshot;
        if (!snapshot.Index.TryGetValue(instrument, out var position))
        {
            return;
        }

        Interlocked.Exchange(
            ref snapshot.ExchangeTicks[position],
            exchangeTime.UtcTicks);
        Interlocked.Exchange(
            ref snapshot.ReceiveTicks[position],
            receiveTime.UtcTicks);
    }

    public InstrumentFreshnessSummary Summarize(
        DateTimeOffset now,
        TimeSpan staleAfter)
    {
        var snapshot = _snapshot;
        var receiving = 0;
        var stale = 0;
        var missing = 0;
        var maxLagSeconds = 0d;
        for (var position = 0; position < snapshot.ReceiveTicks.Length; position++)
        {
            var received = Interlocked.Read(ref snapshot.ReceiveTicks[position]);
            if (received == 0)
            {
                missing++;
                continue;
            }

            var exchange = Interlocked.Read(
                ref snapshot.ExchangeTicks[position]);
            if (exchange != 0)
            {
                var lagSeconds =
                    (received - exchange) / (double)TimeSpan.TicksPerSecond;
                if (lagSeconds > maxLagSeconds)
                {
                    maxLagSeconds = lagSeconds;
                }
            }

            if (now.UtcTicks - received > staleAfter.Ticks)
            {
                stale++;
            }
            else
            {
                receiving++;
            }
        }

        return new InstrumentFreshnessSummary(
            snapshot.Index.Count,
            receiving,
            stale,
            missing,
            maxLagSeconds);
    }

    private sealed record Snapshot(
        Dictionary<InstrumentId, int> Index,
        long[] ExchangeTicks,
        long[] ReceiveTicks);
}
