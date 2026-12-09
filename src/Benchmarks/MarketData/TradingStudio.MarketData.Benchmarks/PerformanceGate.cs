namespace TradingStudio.MarketData.Benchmarks;

public sealed record PerformanceGate(
    string Benchmark,
    string Metric,
    double Limit,
    Func<BenchmarkResult, double> Read,
    bool RequireAtLeast = false);

public static class PerformanceGates
{
    public static IReadOnlyList<PerformanceGate> Defaults { get; } =
    [
        new(
            "snapshot-enqueue-struct",
            "P99 microseconds",
            20,
            result => result.P99Microseconds),
        new(
            "minute-aggregation",
            "P99 microseconds",
            1_000,
            result => result.P99Microseconds),
        new(
            "snapshot-enqueue-struct",
            "Throughput per second",
            200_000,
            result => result.ThroughputPerSecond,
            RequireAtLeast: true),
        new(
            "snapshot-enqueue-struct",
            "Allocated bytes per operation",
            128,
            result => (double)result.AllocatedBytes / result.Operations),
        new(
            "raw-writer",
            "Batch flush P99 milliseconds",
            1_000,
            result => result.P99Microseconds / 1_000),
        new(
            "logging-disabled",
            "Allocated bytes per operation",
            1,
            result => (double)result.AllocatedBytes / result.Operations),
        new(
            "logging-disabled",
            "Throughput per second",
            1_000_000,
            result => result.ThroughputPerSecond,
            RequireAtLeast: true)
    ];

    public static IReadOnlyList<string> Evaluate(
        IEnumerable<BenchmarkResult> results)
    {
        var byName = results.ToDictionary(result => result.Name, StringComparer.Ordinal);
        var failures = new List<string>();
        foreach (var gate in Defaults)
        {
            if (!byName.TryGetValue(gate.Benchmark, out var result))
            {
                failures.Add($"Missing benchmark {gate.Benchmark}.");
                continue;
            }

            var value = gate.Read(result);
            var failed = gate.RequireAtLeast
                ? value < gate.Limit
                : value > gate.Limit;
            if (failed)
            {
                failures.Add(
                    $"{gate.Benchmark} {gate.Metric} failed: " +
                    $"{value:F3} {(gate.RequireAtLeast ? "<" : ">")} {gate.Limit:F3}.");
            }
        }

        return failures;
    }
}
