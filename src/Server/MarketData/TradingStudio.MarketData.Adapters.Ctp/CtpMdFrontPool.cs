namespace TradingStudio.MarketData.Adapters.Ctp;

/// <summary>
/// MD 前置池：按分片固定偏移，重连时轮转到下一个前置，避免所有分片固定在
/// 同一个前置上同步重连。
/// </summary>
public sealed class CtpMdFrontPool
{
    private readonly string[] _fronts;

    public CtpMdFrontPool(IEnumerable<string> fronts)
    {
        ArgumentNullException.ThrowIfNull(fronts);
        _fronts = fronts
            .Select(front => front.Trim())
            .Where(front => front.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (_fronts.Length == 0)
        {
            throw new ArgumentException(
                "至少需要一个 MD 前置地址。",
                nameof(fronts));
        }
    }

    public int Count => _fronts.Length;

    public IReadOnlyList<string> Fronts => _fronts;

    public string GetFront(int shardIndex, int generation)
    {
        if (shardIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(shardIndex));
        }

        if (generation <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(generation));
        }

        return _fronts[(shardIndex + generation - 1) % _fronts.Length];
    }
}
