using System.Text.Json;
using System.Threading.Channels;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Aggregation;
using TradingStudio.MarketData.Benchmarks;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Persistence.DuckDB;
using TradingStudio.MarketData.Storage;
using Microsoft.Extensions.Logging.Abstractions;

internal static class Program
{
    private static async Task<int> Main(string[] arguments)
    {
        var operations = arguments.Length > 0 && int.TryParse(arguments[0], out var parsed)
            ? parsed
            : 200_000;
        var generator = new SyntheticTickGenerator(
            new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(8)));
        var runner = new BenchmarkRunner();
        var results = new List<BenchmarkResult>
        {
            RunSnapshotStruct(runner, generator, operations),
            RunSnapshotClass(runner, generator, operations),
            RunSnapshotRing(runner, generator, operations),
            RunMinuteAggregation(runner, generator, operations),
            RunDisabledLogging(runner, operations)
        };
        results.Add(await RunWriterAsync(generator, Math.Min(operations, 50_000)));
        results.Add(await RunReplayAsync(generator, Math.Min(operations, 20_000)));

        foreach (var result in results)
        {
            Console.WriteLine(
                $"{result.Name}: throughput={result.ThroughputPerSecond:N0}/s " +
                $"p50={result.P50Microseconds:F3}us p95={result.P95Microseconds:F3}us " +
                $"p99={result.P99Microseconds:F3}us p99.9={result.P999Microseconds:F3}us " +
                $"alloc/op={result.AllocatedBytes / (double)result.Operations:F1}B " +
                $"gc=({result.Generation0Collections}/" +
                $"{result.Generation1Collections}/{result.Generation2Collections})");
        }

        var jsonPath = Path.Combine(
            AppContext.BaseDirectory,
            "market-data-benchmarks.json");
        await File.WriteAllTextAsync(
            jsonPath,
            JsonSerializer.Serialize(
                results,
                new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    WriteIndented = true
                }));
        Console.WriteLine($"results: {jsonPath}");

        var failures = PerformanceGates.Evaluate(results);
        foreach (var failure in failures)
        {
            Console.Error.WriteLine($"PERFORMANCE GATE: {failure}");
        }

        return failures.Count == 0 ? 0 : 1;
    }

    private static BenchmarkResult RunDisabledLogging(
        BenchmarkRunner runner,
        int operations) =>
        runner.Run(
            "logging-disabled",
            operations,
            index => LoggingBenchmarks.Tick(
                NullLogger.Instance,
                index,
                index * 0.01));

    private static BenchmarkResult RunSnapshotStruct(
        BenchmarkRunner runner,
        SyntheticTickGenerator generator,
        int operations)
    {
        var channel = Channel.CreateBounded<BenchmarkSnapshot>(
            new BoundedChannelOptions(Math.Max(operations, 1))
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });
        var snapshots = Enumerable.Range(0, operations)
            .Select(index => generator.Snapshot(index))
            .ToArray();
        WarmChannel(channel, snapshots);
        using var stop = new CancellationTokenSource();
        var consumer = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await channel.Reader.WaitToReadAsync(stop.Token);
                channel.Reader.TryRead(out _);
            }
        });
        var result = runner.Run(
            "snapshot-enqueue-struct",
            operations,
            index =>
            {
                if (!channel.Writer.TryWrite(snapshots[index]))
                {
                    throw new InvalidOperationException(
                        "Struct channel benchmark dropped an event.");
                }
            });
        stop.Cancel();
        try
        {
            consumer.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }

        return result;
    }

    private static BenchmarkResult RunSnapshotClass(
        BenchmarkRunner runner,
        SyntheticTickGenerator generator,
        int operations)
    {
        var channel = Channel.CreateBounded<SnapshotClass>(
            new BoundedChannelOptions(Math.Max(operations, 1))
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });
        var snapshots = Enumerable.Range(0, operations)
            .Select(index =>
            {
                var snapshot = generator.Snapshot(index);
                return new SnapshotClass(
                    snapshot.InstrumentId,
                    snapshot.LastPrice,
                    snapshot.CumulativeVolume);
            })
            .ToArray();
        WarmChannel(channel, snapshots);
        using var stop = new CancellationTokenSource();
        var consumer = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await channel.Reader.WaitToReadAsync(stop.Token);
                channel.Reader.TryRead(out _);
            }
        });
        var result = runner.Run(
            "snapshot-enqueue-class",
            operations,
            index =>
            {
                if (!channel.Writer.TryWrite(snapshots[index]))
                {
                    throw new InvalidOperationException(
                        "Class channel benchmark dropped an event.");
                }
            });
        stop.Cancel();
        try
        {
            consumer.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }

        return result;
    }

    private static BenchmarkResult RunSnapshotRing(
        BenchmarkRunner runner,
        SyntheticTickGenerator generator,
        int operations)
    {
        var snapshots = Enumerable.Range(0, operations)
            .Select(index => generator.Snapshot(index))
            .ToArray();
        var ring = new ValueSnapshotRing(Math.Max(operations, 1));
        return runner.Run(
            "snapshot-enqueue-ring",
            operations,
            index =>
            {
                if (!ring.TryWrite(snapshots[index]))
                {
                    throw new InvalidOperationException("Ring benchmark capacity exceeded.");
                }
            });
    }

    private static BenchmarkResult RunMinuteAggregation(
        BenchmarkRunner runner,
        SyntheticTickGenerator generator,
        int operations)
    {
        var catalog = CreateCatalog();
        var instrument = catalogInstrument(catalog);
        var aggregator = new MinuteBarAggregator(catalog);
        var events = Enumerable.Range(0, operations)
            .Select(index => generator.Trade(index, instrument))
            .ToArray();
        return runner.Run(
            "minute-aggregation",
            operations,
            index =>
            {
                aggregator.TryProcess(
                    events[index],
                    out _);
            });
    }

    private static async Task<BenchmarkResult> RunWriterAsync(
        SyntheticTickGenerator generator,
        int operations)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Benchmarks",
            Guid.NewGuid().ToString("N"));
        var store = new TimedRawStore(
            new DuckDbRawMarketDataStore(
                Path.Combine(directory, "writer.duckdb"),
                "benchmark",
                "synthetic"));
        await using var writer = new RawMarketDataWriter(
            store,
            "synthetic",
            queueCapacity: operations + 1,
            batchSize: 2_000,
            flushInterval: TimeSpan.FromSeconds(10));
        var instrument = new InstrumentId(1);
        var started = System.Diagnostics.Stopwatch.StartNew();
        for (var index = 0; index < operations; index++)
        {
            if (!writer.TryWrite(generator.Trade(index, instrument)))
            {
                throw new InvalidOperationException("Writer dropped a benchmark event.");
            }

        }

        await writer.DisposeAsync();
        started.Stop();
        var metrics = writer.GetMetrics();
        if (metrics.Failure is not null || metrics.Dropped != 0)
        {
            throw new InvalidOperationException(
                $"Writer benchmark failed: {metrics.Failure?.Message}; drops={metrics.Dropped}.");
        }

        var result = new BenchmarkResult(
            "raw-writer",
            operations,
            started.Elapsed.TotalMilliseconds,
            operations / started.Elapsed.TotalSeconds,
            store.Percentile(0.50),
            store.Percentile(0.95),
            store.Percentile(0.99),
            store.Percentile(0.999),
            0,
            0,
            0,
            0);
        Directory.Delete(directory, recursive: true);
        return result;
    }

    private static void WarmChannel<T>(Channel<T> channel, T[] values)
    {
        foreach (var value in values)
        {
            if (!channel.Writer.TryWrite(value))
            {
                throw new InvalidOperationException(
                    "Channel warmup exceeded benchmark capacity.");
            }
        }

        while (channel.Reader.TryRead(out _))
        {
        }
    }

    private static async Task<BenchmarkResult> RunReplayAsync(
        SyntheticTickGenerator generator,
        int operations)
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Benchmarks",
            Guid.NewGuid().ToString("N"),
            "raw.duckdb");
        await using (var store = new DuckDbRawMarketDataStore(path, "benchmark", "synthetic"))
        {
            var records = Enumerable.Range(0, operations)
                .Select(index => new RawMarketDataRecord(
                    generator.Trade(index, new InstrumentId(1)),
                    CoreSchemaVersion(),
                    "benchmark",
                    "synthetic"))
                .ToArray();
            await store.WriteRawBatchAsync(records, CancellationToken.None);
            var started = System.Diagnostics.Stopwatch.StartNew();
            var count = 0;
            await foreach (var record in store.ReplayAsync(
                new InstrumentId(1),
                DateTimeOffset.MinValue,
                DateTimeOffset.MaxValue,
                CancellationToken.None))
            {
                count++;
            }

            started.Stop();
            if (count != operations)
            {
                throw new InvalidOperationException(
                    $"Replay count {count} did not match {operations}.");
            }

            return new BenchmarkResult(
                "raw-replay",
                operations,
                started.Elapsed.TotalMilliseconds,
                operations / started.Elapsed.TotalSeconds,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0);
        }
    }

    private static InstrumentCatalog CreateCatalog()
    {
        var catalog = new InstrumentCatalog();
        var key = new InstrumentKey(
            "CN",
            "SHFE",
            "RB",
            "RB2701",
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, 1, 15));
        catalog.AddOrUpdate(new InstrumentDefinition(
            InstrumentIdFactory.Create(key),
            key,
            1m,
            10m,
            1,
            null,
            null,
            ChinaFuturesSessions.CreateSessions("SHFE", "RB")));
        return catalog;
    }

    private static InstrumentId catalogInstrument(InstrumentCatalog catalog)
    {
        var key = new InstrumentKey(
            "CN",
            "SHFE",
            "RB",
            "RB2701",
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, 1, 15));
        return catalog.TryGet(key, out var definition)
            ? definition.Id
            : throw new InvalidOperationException("Benchmark instrument is unavailable.");
    }

    private static int CoreSchemaVersion() => TradingStudio.MarketData.Core.SchemaVersion.Current;

    private sealed record SnapshotClass(
        string InstrumentId,
        double LastPrice,
        int CumulativeVolume);

    private sealed class ValueSnapshotRing
    {
        private readonly BenchmarkSnapshot[] _buffer;
        private long _writeIndex;

        public ValueSnapshotRing(int capacity)
        {
            _buffer = new BenchmarkSnapshot[capacity];
        }

        public bool TryWrite(in BenchmarkSnapshot value)
        {
            var index = Interlocked.Read(ref _writeIndex);
            if (index >= _buffer.Length)
            {
                return false;
            }

            _buffer[index] = value;
            Interlocked.Exchange(ref _writeIndex, index + 1);
            return true;
        }
    }

    private sealed class TimedRawStore : IRawMarketDataStore
    {
        private readonly IRawMarketDataStore _inner;
        private readonly List<double> _batchMicroseconds = [];

        public TimedRawStore(IRawMarketDataStore inner)
        {
            _inner = inner;
        }

        public ValueTask OpenAsync(CancellationToken cancellationToken) =>
            _inner.OpenAsync(cancellationToken);

        public async ValueTask WriteRawBatchAsync(
            ReadOnlyMemory<RawMarketDataRecord> events,
            CancellationToken cancellationToken)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            await _inner.WriteRawBatchAsync(events, cancellationToken);
            _batchMicroseconds.Add(
                System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMicroseconds);
        }

        public async IAsyncEnumerable<RawMarketDataRecord> ReplayAsync(
            InstrumentId instrument,
            DateTimeOffset start,
            DateTimeOffset end,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            await foreach (var record in _inner.ReplayAsync(
                instrument,
                start,
                end,
                cancellationToken))
            {
                yield return record;
            }
        }

        public ValueTask<long?> GetCheckpointAsync(
            CancellationToken cancellationToken) =>
            _inner.GetCheckpointAsync(cancellationToken);

        public ValueTask CheckpointAsync(CancellationToken cancellationToken) =>
            _inner.CheckpointAsync(cancellationToken);

        public ValueTask DisposeAsync() => _inner.DisposeAsync();

        public double Percentile(double percentile)
        {
            if (_batchMicroseconds.Count == 0)
            {
                return 0;
            }

            _batchMicroseconds.Sort();
            var index = (int)Math.Ceiling(percentile * _batchMicroseconds.Count) - 1;
            return _batchMicroseconds[Math.Clamp(index, 0, _batchMicroseconds.Count - 1)];
        }
    }
}
