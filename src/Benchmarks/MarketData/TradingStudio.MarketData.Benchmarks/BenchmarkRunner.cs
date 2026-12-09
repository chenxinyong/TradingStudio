using System.Diagnostics;

namespace TradingStudio.MarketData.Benchmarks;

public sealed class BenchmarkRunner
{
    public BenchmarkResult Run(
        string name,
        int operations,
        Action<int> operation,
        Action? warmup = null)
    {
        warmup?.Invoke();
        var histogram = new LatencyHistogram(operations);
        CollectGarbage();
        var initialAllocated = GC.GetAllocatedBytesForCurrentThread();
        var generation0 = GC.CollectionCount(0);
        var generation1 = GC.CollectionCount(1);
        var generation2 = GC.CollectionCount(2);
        var stopwatch = Stopwatch.StartNew();
        for (var index = 0; index < operations; index++)
        {
            var started = Stopwatch.GetTimestamp();
            operation(index);
            histogram.Add(Stopwatch.GetElapsedTime(started).TotalNanoseconds);
        }

        stopwatch.Stop();
        var elapsed = stopwatch.Elapsed.TotalMilliseconds;
        return new BenchmarkResult(
            name,
            operations,
            elapsed,
            operations / stopwatch.Elapsed.TotalSeconds,
            histogram.Percentile(0.50) / 1_000,
            histogram.Percentile(0.95) / 1_000,
            histogram.Percentile(0.99) / 1_000,
            histogram.Percentile(0.999) / 1_000,
            GC.GetAllocatedBytesForCurrentThread() - initialAllocated,
            GC.CollectionCount(0) - generation0,
            GC.CollectionCount(1) - generation1,
            GC.CollectionCount(2) - generation2);
    }

    private static void CollectGarbage()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
