namespace TradingStudio.MarketData.Core;

public sealed class ExponentialBackoff
{
    private readonly TimeSpan _initial;
    private readonly TimeSpan _maximum;
    private readonly Random _random;

    public ExponentialBackoff(
        TimeSpan initial,
        TimeSpan maximum,
        Random? random = null)
    {
        if (initial <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(initial));
        }

        if (maximum < initial)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum));
        }

        _initial = initial;
        _maximum = maximum;
        _random = random ?? Random.Shared;
    }

    public TimeSpan GetDelay(int failedAttempt)
    {
        if (failedAttempt <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(failedAttempt));
        }

        var exponent = Math.Min(failedAttempt - 1, 20);
        var baseMilliseconds = _initial.TotalMilliseconds * Math.Pow(2, exponent);
        var cappedMilliseconds = Math.Min(baseMilliseconds, _maximum.TotalMilliseconds);
        var jitter = 0.8 + (_random.NextDouble() * 0.4);
        return TimeSpan.FromMilliseconds(cappedMilliseconds * jitter);
    }
}
