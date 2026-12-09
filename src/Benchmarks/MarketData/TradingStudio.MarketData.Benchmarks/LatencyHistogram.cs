namespace TradingStudio.MarketData.Benchmarks;

public sealed class LatencyHistogram
{
    private readonly double[] _ticks;
    private int _count;

    public LatencyHistogram(int capacity)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _ticks = new double[capacity];
    }

    public void Add(double nanoseconds)
    {
        if (_count >= _ticks.Length)
        {
            throw new InvalidOperationException("Latency sample capacity exceeded.");
        }

        _ticks[_count++] = nanoseconds;
    }

    public double Percentile(double percentile)
    {
        if (_count == 0)
        {
            throw new InvalidOperationException("No latency samples were recorded.");
        }

        Array.Sort(_ticks, 0, _count);
        var index = (int)Math.Ceiling(percentile * _count) - 1;
        return _ticks[Math.Clamp(index, 0, _count - 1)];
    }
}
