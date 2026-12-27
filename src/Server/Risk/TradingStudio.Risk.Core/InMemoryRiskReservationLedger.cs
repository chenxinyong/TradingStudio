using TradingStudio.Risk.Abstractions;

namespace TradingStudio.Risk.Core;

/// <summary>进程内风控额度预占账本（后续可替换为事务持久化实现）。</summary>
public sealed class InMemoryRiskReservationLedger : IRiskReservationLedger
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public bool TryReserve(
        string reservationId,
        string accountId,
        decimal margin,
        decimal notional,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reservationId) ||
            string.IsNullOrWhiteSpace(accountId) ||
            margin < 0 ||
            notional < 0)
        {
            return false;
        }

        lock (_gate)
        {
            if (_entries.ContainsKey(reservationId))
            {
                return false;
            }

            _entries.Add(
                reservationId,
                new Entry(accountId, margin, notional, now));
            return true;
        }
    }

    public bool Release(string reservationId)
    {
        if (string.IsNullOrWhiteSpace(reservationId))
        {
            return false;
        }

        lock (_gate)
        {
            return _entries.Remove(reservationId);
        }
    }

    public RiskReservationSummary GetSummary(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        lock (_gate)
        {
            var margin = 0m;
            var notional = 0m;
            var count = 0;
            foreach (var entry in _entries.Values)
            {
                if (!string.Equals(entry.AccountId, accountId, StringComparison.Ordinal))
                {
                    continue;
                }

                margin += entry.Margin;
                notional += entry.Notional;
                count++;
            }

            return new RiskReservationSummary(margin, notional, count);
        }
    }

    private sealed record Entry(
        string AccountId,
        decimal Margin,
        decimal Notional,
        DateTimeOffset CreatedAt);
}
