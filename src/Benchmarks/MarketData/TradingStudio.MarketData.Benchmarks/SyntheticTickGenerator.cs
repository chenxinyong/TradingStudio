using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Benchmarks;

public sealed class SyntheticTickGenerator
{
    private readonly DateTimeOffset _start;
    private readonly int _instrumentCount;

    public SyntheticTickGenerator(
        DateTimeOffset start,
        int instrumentCount = 100)
    {
        if (instrumentCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(instrumentCount));
        }

        _start = start;
        _instrumentCount = instrumentCount;
    }

    public BenchmarkSnapshot Snapshot(long sequence)
    {
        var instrumentIndex = (int)(sequence % _instrumentCount);
        var timestamp = _start.AddMilliseconds(sequence / _instrumentCount * 10);
        var instrument = $"rb{2601 + instrumentIndex % 12:D4}";
        var cumulative = checked((int)(1_000 + sequence / _instrumentCount));
        var price = 3000 + (double)(sequence % 20);
        return new BenchmarkSnapshot(
            instrument,
            "SHFE",
            timestamp.ToString("yyyyMMdd"),
            timestamp.ToString("yyyyMMdd"),
            timestamp.ToUniversalTime(),
            price,
            cumulative,
            price * cumulative,
            price - 1,
            5,
            price + 1,
            4,
            50_000,
            price - 50,
            4_000,
            2_000,
            timestamp.ToString("HH:mm:ss"),
            timestamp.Millisecond);
    }

    public MarketDataEnvelope Trade(long sequence, InstrumentId instrument)
    {
        var timestamp = _start.AddMilliseconds(sequence * 10);
        var price = 3000m + sequence % 20;
        return new MarketDataEnvelope(
            new MarketEventHeader(
                instrument,
                timestamp,
                timestamp.ToUniversalTime(),
                sequence,
                MarketEventKind.Trade,
                "synthetic",
                DataQuality.Complete),
            new TradeEvent(
                price,
                0,
                checked((long)(1_000 + sequence)),
                price * checked((long)(1_000 + sequence)),
                TradeDirection.Unknown));
    }
}
