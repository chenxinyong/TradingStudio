using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Worker;

internal sealed record ShardReconnectSummary(
    int Shard,
    string Reason,
    int Contracts,
    TimeSpan Outage,
    int ReconnectCount);

/// <summary>
/// 汇总单次断线到恢复的耗时、原因和累计重连次数，避免只留下分散的
/// Disconnected/Reconnecting/Connected 日志。
/// </summary>
internal sealed class ShardReconnectTracker
{
    private readonly Dictionary<int, State> _states = [];
    private readonly object _gate = new();

    public ShardReconnectSummary? Observe(
        int shard,
        ConnectionStateChanged changed,
        int contracts = 0)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(shard, out var state))
            {
                state = new State();
                _states[shard] = state;
            }

            switch (changed.State)
            {
                case SessionConnectionState.Disconnected:
                    state.DisconnectedAt ??= changed.Timestamp;
                    state.Reason = changed.Reason ?? state.Reason;
                    return null;
                case SessionConnectionState.Reconnecting:
                    state.DisconnectedAt ??= changed.Timestamp;
                    state.Reason = changed.Reason ?? state.Reason;
                    return null;
                case SessionConnectionState.Connected:
                    if (state.DisconnectedAt is not { } disconnectedAt)
                    {
                        return null;
                    }

                    state.ReconnectCount++;
                    var outage = changed.Timestamp - disconnectedAt;
                    if (outage < TimeSpan.Zero)
                    {
                        outage = TimeSpan.Zero;
                    }

                    var summary = new ShardReconnectSummary(
                        shard,
                        string.IsNullOrWhiteSpace(state.Reason)
                            ? "未知原因"
                            : state.Reason,
                        contracts,
                        outage,
                        state.ReconnectCount);
                    state.DisconnectedAt = null;
                    state.Reason = null;
                    return summary;
                case SessionConnectionState.Stopped:
                    state.DisconnectedAt = null;
                    state.Reason = null;
                    return null;
                default:
                    return null;
            }
        }
    }

    private sealed class State
    {
        public DateTimeOffset? DisconnectedAt { get; set; }

        public string? Reason { get; set; }

        public int ReconnectCount { get; set; }
    }
}
