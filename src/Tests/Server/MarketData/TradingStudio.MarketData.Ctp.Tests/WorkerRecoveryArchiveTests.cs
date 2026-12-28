using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Archive.Parquet;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Persistence.DuckDB;
using TradingStudio.MarketData.Worker;
using TradingStudio.MarketData.Storage;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class WorkerRecoveryArchiveTests
{
    private string _directory = null!;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Worker.Recovery",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public async Task RecoversMinuteBarsFromRawEvents()
    {
        var databasePath = Path.Combine(_directory, "market.duckdb");
        var (catalog, plan) = CreatePlan();
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var events = new[]
        {
            Trade(plan[0].Definition.Id, 1, start, 100m, 1_000, 100_000m),
            Trade(plan[0].Definition.Id, 2, start.AddSeconds(30), 101m, 1_005, 100_505m),
            Trade(plan[0].Definition.Id, 3, start.AddMinutes(1), 102m, 1_010, 101_010m)
        };
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        await store.WriteRawBatchAsync(events, CancellationToken.None);

        var rebuilt = await new WorkerRecoveryService(
            catalog,
            store,
            store,
            store).RecoverAsync(
                plan,
                start,
                start.AddMinutes(2),
                CancellationToken.None);
        var bars = new List<MarketBar>();
        await foreach (var bar in store.ReadMinuteBarsAsync(
            plan[0].Definition.Id,
            start,
            start.AddMinutes(2),
            CancellationToken.None))
        {
            bars.Add(bar);
        }

        Assert.That(rebuilt, Is.EqualTo(2));
        Assert.That(bars, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task RecoversWhenStartFallsInsideAMinute()
    {
        var databasePath = Path.Combine(_directory, "market-partial-minute.duckdb");
        var (catalog, plan) = CreatePlan();
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            30,
            TimeSpan.FromHours(8));
        var events = new[]
        {
            Trade(plan[0].Definition.Id, 1, start.AddSeconds(15), 100m, 1_000, 100_000m),
            Trade(plan[0].Definition.Id, 2, start.AddSeconds(45), 101m, 1_005, 100_505m),
            Trade(plan[0].Definition.Id, 3, start.AddMinutes(2), 102m, 1_010, 101_010m)
        };
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        await store.WriteRawBatchAsync(events, CancellationToken.None);

        var rebuilt = await new WorkerRecoveryService(
            catalog,
            store,
            store,
            store).RecoverAsync(
                plan,
                start,
                start.AddMinutes(3),
                CancellationToken.None);
        var bars = new List<MarketBar>();
        await foreach (var bar in store.ReadMinuteBarsAsync(
            plan[0].Definition.Id,
            start.AddMinutes(-1),
            start.AddMinutes(4),
            CancellationToken.None))
        {
            bars.Add(bar);
        }

        Assert.That(rebuilt, Is.EqualTo(3));
        Assert.That(bars, Has.Count.EqualTo(3));
        Assert.That(bars[0].Start.Minute, Is.EqualTo(0));
    }

    [Test]
    public async Task ArchivesCompletedTradingDayAndVerifiesCatalog()
    {
        var databasePath = Path.Combine(_directory, "market.duckdb");
        var archivePath = Path.Combine(_directory, "archive");
        var (_, plan) = CreatePlan();
        var tradingDay = new DateOnly(2026, 12, 3);
        var start = new DateTimeOffset(
            2026,
            12,
            2,
            21,
            0,
            0,
            TimeSpan.FromHours(8));
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        await store.WriteRawBatchAsync(
            new[] { Trade(
                plan[0].Definition.Id,
                1,
                start,
                100m,
                1_000,
                100_000m) },
            CancellationToken.None);
        await store.UpsertMinuteBarsAsync(
            new[]
            {
                Bar(plan[0].Definition.Id, start, tradingDay)
            },
            CancellationToken.None);
        var archive = new ParquetArchive(archivePath);
        var partitions = await new WorkerArchiveService(
            store,
            store,
            store,
            archive).ArchiveDayAsync(
                plan,
                tradingDay,
                CancellationToken.None);

        Assert.That(partitions, Is.GreaterThanOrEqualTo(2));
        Assert.That(
            await archive.VerifyAsync(CancellationToken.None),
            Is.True);
    }

    [Test]
    public async Task ArchivesMondayIncludingFridayNightSession()
    {
        var databasePath = Path.Combine(_directory, "monday.duckdb");
        var archivePath = Path.Combine(_directory, "monday-archive");
        var (_, plan) = CreatePlan();
        var tradingDay = new DateOnly(2026, 12, 7);
        var fridayNight = new DateTimeOffset(
            2026,
            12,
            4,
            21,
            0,
            0,
            TimeSpan.FromHours(8));
        var mondayDay = new DateTimeOffset(
            2026,
            12,
            7,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        await store.WriteRawBatchAsync(
            new[]
            {
                Trade(
                    plan[0].Definition.Id,
                    1,
                    fridayNight,
                    100m,
                    1_000,
                    100_000m),
                Trade(
                    plan[0].Definition.Id,
                    2,
                    mondayDay,
                    101m,
                    1_005,
                    100_505m)
            },
            CancellationToken.None);
        await store.UpsertMinuteBarsAsync(
            new[]
            {
                Bar(plan[0].Definition.Id, fridayNight, tradingDay),
                Bar(plan[0].Definition.Id, mondayDay, tradingDay)
            },
            CancellationToken.None);
        var archive = new ParquetArchive(archivePath);
        var partitions = await new WorkerArchiveService(
            store,
            store,
            store,
            archive).ArchiveDayAsync(
                plan,
                tradingDay,
                CancellationToken.None);

        var catalog = await archive.ReadCatalogAsync(CancellationToken.None);
        var entry = catalog.Entries.Single(item =>
            item.DataSet == "raw" &&
            item.TradingDay == tradingDay &&
            item.InstrumentId == plan[0].Definition.Id.Value);
        var raw = await archive.ReadRawAsync(
            entry.RelativePath,
            CancellationToken.None);

        Assert.That(partitions, Is.GreaterThanOrEqualTo(2));
        Assert.That(
            raw.Select(record => record.Event.Header.ExchangeTime),
            Is.EquivalentTo(new[] { fridayNight, mondayDay }));
    }

    [Test]
    public async Task PersistsArchivedThroughCursor()
    {
        var databasePath = Path.Combine(_directory, "archive-state.duckdb");
        var statePath = Path.Combine(_directory, "archive-state.txt");
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        var service = new WorkerArchiveService(
            store,
            store,
            store,
            new ParquetArchive(Path.Combine(_directory, "state-archive")),
            statePath);

        Assert.That(
            await service.ReadArchivedThroughAsync(CancellationToken.None),
            Is.Null);
        await service.WriteArchivedThroughAsync(
            new DateOnly(2026, 12, 4),
            CancellationToken.None);
        Assert.That(
            await service.ReadArchivedThroughAsync(CancellationToken.None),
            Is.EqualTo(new DateOnly(2026, 12, 4)));
    }

    [Test]
    public async Task RouterIsolatesRawQueueFullWithoutThrowing()
    {
        // MD-03：Raw 队列满时 Router 不抛异常/不触发分片重连，记录丢弃计数并由缺口超时兜底。
        var (catalog, plan) = CreatePlan();
        var store = new BlockingRawStore();
        await using var rawWriter = new RawMarketDataWriter(
            store,
            "ctp-test",
            queueCapacity: 1,
            batchSize: 1,
            flushInterval: TimeSpan.FromMinutes(1));
        await using var barWriter = new MinuteBarWriter(
            store,
            queueCapacity: 1,
            batchSize: 1,
            flushInterval: TimeSpan.FromMinutes(1));
        using var hub = new MarketEventHub(10);
        var router = new WorkerEventRouter(rawWriter, barWriter, hub, catalog);
        var start = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(8));
        try
        {
            Assert.That(
                () =>
                {
                    for (var index = 1; index <= 10; index++)
                    {
                        router.Route(Trade(
                            plan[0].Definition.Id,
                            index,
                            start.AddMilliseconds(index),
                            100m + index,
                            1_000 + index,
                            100_000m).Event);
                    }
                },
                Throws.Nothing);
        }
        finally
        {
            store.Release.TrySetResult();
        }

        Assert.That(router.RawQueueDrops, Is.GreaterThan(0));
        Assert.That(rawWriter.GetMetrics().Dropped, Is.GreaterThan(0));
    }

    [Test]
    public async Task RouterFansOutRawBarsAndConsumerEvents()
    {
        var (catalog, plan) = CreatePlan();
        var databasePath = Path.Combine(_directory, "router.duckdb");
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        await using var rawWriter = new RawMarketDataWriter(
            store,
            "ctp-test",
            queueCapacity: 20,
            batchSize: 2,
            disposeStore: false);
        await using var barWriter = new MinuteBarWriter(
            store,
            store,
            queueCapacity: 20,
            batchSize: 2);
        using var hub = new MarketEventHub(20);
        using var subscription = hub.Subscribe(
            plan[0].Definition.Id,
            MarketEventKind.Trade);
        var router = new WorkerEventRouter(
            rawWriter,
            barWriter,
            hub,
            catalog);
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        router.Route(Trade(
            plan[0].Definition.Id,
            1,
            start,
            100m,
            1_000,
            100_000m).Event);
        router.Route(Trade(
            plan[0].Definition.Id,
            2,
            start.AddSeconds(30),
            101m,
            1_005,
            100_505m).Event);
        router.Route(Trade(
            plan[0].Definition.Id,
            3,
            start.AddMinutes(1),
            102m,
            1_010,
            101_010m).Event);
        router.Flush();
        await using var reader = subscription.ReadAllAsync(
            CancellationToken.None).GetAsyncEnumerator();
        Assert.That(await reader.MoveNextAsync(), Is.True);

        await barWriter.DisposeAsync();
        await rawWriter.DisposeAsync();
        var bars = new List<MarketBar>();
        await foreach (var bar in store.ReadMinuteBarsAsync(
            plan[0].Definition.Id,
            start,
            start.AddMinutes(2),
            CancellationToken.None))
        {
            bars.Add(bar);
        }

        var raw = new List<RawMarketDataRecord>();
        await foreach (var record in store.ReplayAsync(
            plan[0].Definition.Id,
            start,
            start.AddMinutes(2),
            CancellationToken.None))
        {
            raw.Add(record);
        }

        Assert.That(raw, Has.Count.EqualTo(3));
        Assert.That(bars, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task HydratesActiveMinuteAcrossRestart()
    {
        var (catalog, plan) = CreatePlan();
        var databasePath = Path.Combine(_directory, "hydrate.duckdb");
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var records = new[]
        {
            Trade(
                plan[0].Definition.Id,
                1,
                start.AddSeconds(-1),
                99m,
                995,
                99_505m),
            Trade(
                plan[0].Definition.Id,
                2,
                start.AddSeconds(30),
                101m,
                1_000,
                101_000m)
        };
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        await store.WriteRawBatchAsync(records, CancellationToken.None);
        await store.UpsertMinuteBarsAsync(
            new[]
            {
                Bar(
                    plan[0].Definition.Id,
                    start,
                    new DateOnly(2026, 12, 3)) with
                {
                    Revision = 2
                }
            },
            CancellationToken.None);
        var aggregator = new TradingStudio.MarketData.Aggregation.MinuteBarAggregator(catalog);
        await new WorkerRecoveryService(
            catalog,
            store,
            store,
            store).HydrateAsync(
                aggregator,
                plan,
                start,
                start.AddSeconds(50),
                CancellationToken.None);
        aggregator.TryProcess(
            Trade(
                plan[0].Definition.Id,
                3,
                start.AddSeconds(45),
                102m,
                1_005,
                101_505m).Event,
            out _);

        var bar = aggregator.Flush().Single();

        Assert.That(bar.Volume, Is.EqualTo(5m));
        Assert.That(bar.Open, Is.EqualTo(101m));
        Assert.That(bar.Close, Is.EqualTo(102m));
        Assert.That(bar.TradeCount, Is.EqualTo(2));
        Assert.That(bar.Revision, Is.EqualTo(2));
    }

    private static (InstrumentCatalog Catalog, IReadOnlyList<SubscriptionPlanItem> Plan)
        CreatePlan()
    {
        var catalog = new InstrumentCatalog();
        var planner = new WorkerSubscriptionPlanner(catalog);
        var contract = new CtpInstrument(
            "rb2612",
            "SHFE",
            true,
            "Futures",
            1m,
            10,
            new DateOnly(2026, 12, 15));
        return (catalog, planner.Build(["rb2612"], [contract], 1));
    }

    private sealed class BlockingRawStore : IRawMarketDataStore, IMinuteBarStore
    {
        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask OpenAsync(CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public async ValueTask WriteRawBatchAsync(
            ReadOnlyMemory<RawMarketDataRecord> events,
            CancellationToken cancellationToken) =>
            await Release.Task.WaitAsync(cancellationToken);

        public IAsyncEnumerable<RawMarketDataRecord> ReplayAsync(
            InstrumentId instrument,
            DateTimeOffset start,
            DateTimeOffset end,
            CancellationToken cancellationToken) => Empty<RawMarketDataRecord>();

        public ValueTask<long?> GetCheckpointAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<long?>(null);

        public ValueTask CheckpointAsync(CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask UpsertMinuteBarsAsync(
            ReadOnlyMemory<MarketBar> bars,
            CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask ReplaceMinuteBarsAsync(
            InstrumentId instrument,
            DateTimeOffset start,
            DateTimeOffset end,
            ReadOnlyMemory<MarketBar> bars,
            CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public IAsyncEnumerable<MarketBar> ReadMinuteBarsAsync(
            InstrumentId instrument,
            DateTimeOffset start,
            DateTimeOffset end,
            CancellationToken cancellationToken) => Empty<MarketBar>();

        public ValueTask DisposeAsync()
        {
            Release.TrySetResult();
            return ValueTask.CompletedTask;
        }

        private static async IAsyncEnumerable<T> Empty<T>()
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private static RawMarketDataRecord Trade(
        InstrumentId instrument,
        long sequence,
        DateTimeOffset time,
        decimal price,
        long cumulativeVolume,
        decimal cumulativeTurnover) =>
        new(
            new MarketDataEnvelope(
                new MarketEventHeader(
                    instrument,
                    time,
                    time.ToUniversalTime(),
                    sequence,
                    MarketEventKind.Trade,
                    "test",
                    DataQuality.Complete),
                new TradeEvent(
                    price,
                    0,
                    cumulativeVolume,
                    cumulativeTurnover,
                    TradeDirection.Unknown)),
            1,
            "test",
            "ctp-test");

    private static MarketBar Bar(
        InstrumentId instrument,
        DateTimeOffset start,
        DateOnly tradingDay) =>
        new(
            instrument,
            BarResolution.Minute,
            tradingDay,
            "Night",
            start,
            start.AddMinutes(1),
            100m,
            101m,
            99m,
            100m,
            5m,
            500m,
            1,
            50_000m,
            98m,
            true,
            true,
            false,
            0,
            DataQuality.Complete,
            1);
}
