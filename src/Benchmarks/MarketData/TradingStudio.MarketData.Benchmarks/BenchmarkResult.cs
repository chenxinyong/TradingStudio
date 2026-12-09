namespace TradingStudio.MarketData.Benchmarks;

public sealed record BenchmarkResult(
    string Name,
    long Operations,
    double ElapsedMilliseconds,
    double ThroughputPerSecond,
    double P50Microseconds,
    double P95Microseconds,
    double P99Microseconds,
    double P999Microseconds,
    long AllocatedBytes,
    long Generation0Collections,
    long Generation1Collections,
    long Generation2Collections);
