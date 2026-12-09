namespace TradingStudio.MarketData.Core;

/// <summary>
/// Supplies monotonic event sequences across sessions and shards.
/// </summary>
public sealed class MarketEventSequence
{
    private long _value;

    public MarketEventSequence(long initialValue = 0)
    {
        if (initialValue < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initialValue));
        }

        _value = initialValue;
    }

    public long Current => Interlocked.Read(ref _value);

    public long Next() => Interlocked.Increment(ref _value);
}
