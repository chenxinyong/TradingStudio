using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Aggregation;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Persistence.DuckDB;
using TradingStudio.MarketData.Storage;
using NUnit.Framework;

namespace TradingStudio.MarketData.Persistence.DuckDB.Tests;

public sealed class DuckDbRawMarketDataStoreTests
{
    private string _directory = null!;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Persistence.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public async Task WritesBatchAndReplaysInEventTimeOrder()
    {
        var path = Path.Combine(_directory, "raw.duckdb");
        var records = new[]
        {
            Record(3, new DateTimeOffset(2026, 12, 2, 13, 31, 0, TimeSpan.Zero)),
            Record(1, new DateTimeOffset(2026, 12, 2, 13, 30, 0, TimeSpan.Zero)),
            Record(2, new DateTimeOffset(2026, 12, 2, 13, 30, 0, TimeSpan.Zero))
        };
        await using (var store = new DuckDbRawMarketDataStore(path, "test", "ctp-test"))
        {
            await store.OpenAsync(CancellationToken.None);
            await store.WriteRawBatchAsync(records, CancellationToken.None);
            Assert.That(await store.GetCheckpointAsync(CancellationToken.None), Is.EqualTo(3));
        }

        await using var reopened = new DuckDbRawMarketDataStore(path);
        var replay = new List<RawMarketDataRecord>();
        await foreach (var record in reopened.ReplayAsync(
            new InstrumentId(10),
            DateTimeOffset.MinValue,
            DateTimeOffset.MaxValue,
            CancellationToken.None))
        {
            replay.Add(record);
        }

        Assert.Multiple(() =>
        {
            Assert.That(
                replay.Select(record => record.Event.Header.Sequence),
                Is.EqualTo(new long[] { 1, 2, 3 }));
            Assert.That(replay[0].SchemaVersion, Is.EqualTo(SchemaVersion.Current));
            Assert.That(replay[0].WriterVersion, Is.EqualTo("test"));
            Assert.That(replay[0].SourceAdapterVersion, Is.EqualTo("ctp-test"));
        });
    }

    [Test]
    public async Task UpsertsAndReadsInstrumentMapping()
    {
        var path = Path.Combine(_directory, "instruments.duckdb");
        await using var store = new DuckDbRawMarketDataStore(path);
        var key = new InstrumentKey(
            "CN",
            "SHFE",
            "RB",
            "rb2701",
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, 1, 15));
        var definition = new InstrumentDefinition(
            new InstrumentId(1001),
            key,
            1m,
            10m,
            1,
            null,
            null,
            []);

        await store.UpsertInstrumentsAsync(
            [definition],
            CancellationToken.None);
        await store.UpsertInstrumentsAsync(
            [definition with { ActiveFrom = new DateTimeOffset(
                2026, 1, 1, 0, 0, 0, TimeSpan.Zero) }],
            CancellationToken.None);

        var all = await store.ReadInstrumentsAsync(
            null,
            null,
            null,
            CancellationToken.None);
        var filtered = await store.ReadInstrumentsAsync(
            "shfe",
            "rb",
            "RB2701",
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(all, Has.Count.EqualTo(1));
            Assert.That(all[0].Id, Is.EqualTo(new InstrumentId(1001)));
            Assert.That(all[0].Exchange, Is.EqualTo("SHFE"));
            Assert.That(all[0].Product, Is.EqualTo("RB"));
            Assert.That(all[0].Symbol, Is.EqualTo("rb2701"));
            Assert.That(all[0].SecurityType, Is.EqualTo(SecurityType.Future));
            Assert.That(all[0].Expiry, Is.EqualTo(new DateOnly(2027, 1, 15)));
            Assert.That(all[0].ActiveFrom, Is.Not.Null);
            Assert.That(filtered, Has.Count.EqualTo(1));
            Assert.That(
                filtered[0].Id,
                Is.EqualTo(new InstrumentId(1001)));
        });
    }

    [Test]
    public async Task ReopenRetainsCheckpointAndEvents()
    {
        var path = Path.Combine(_directory, "recover.duckdb");
        await using (var store = new DuckDbRawMarketDataStore(path))
        {
            await store.OpenAsync(CancellationToken.None);
            await store.WriteRawBatchAsync(
                new[] { Record(42) },
                CancellationToken.None);
        }

        await using var reopened = new DuckDbRawMarketDataStore(path);
        Assert.That(
            await reopened.GetCheckpointAsync(CancellationToken.None),
            Is.EqualTo(42));
    }

    [Test]
    public async Task ReopenedCheckpointCoversAllRawSequences()
    {
        var path = Path.Combine(_directory, "sequence-seed.duckdb");
        await using (var store = new DuckDbRawMarketDataStore(path))
        {
            await store.OpenAsync(CancellationToken.None);
            await store.WriteRawBatchAsync(
                new[] { Record(1), Record(2), Record(3) },
                CancellationToken.None);
        }

        await using var reopened = new DuckDbRawMarketDataStore(path);
        var checkpoint = await reopened.GetCheckpointAsync(CancellationToken.None);
        Assert.That(checkpoint, Is.EqualTo(3));

        var sequence = new MarketEventSequence(checkpoint ?? 0);
        var next = sequence.Next();
        Assert.That(next, Is.EqualTo(4));
        await reopened.WriteRawBatchAsync(
            new[] { Record(next) },
            CancellationToken.None);
        Assert.That(
            await reopened.GetCheckpointAsync(CancellationToken.None),
            Is.EqualTo(4));
    }

    [Test]
    public async Task CheckpointDoesNotRegressWhenSequenceRepeats()
    {
        var path = Path.Combine(_directory, "checkpoint-monotonic.duckdb");
        await using var store = new DuckDbRawMarketDataStore(path);
        await store.OpenAsync(CancellationToken.None);
        await store.WriteRawBatchAsync(
            new[] { Record(100) },
            CancellationToken.None);
        await store.WriteRawBatchAsync(
            new[] { Record(1) },
            CancellationToken.None);

        Assert.That(
            await store.GetCheckpointAsync(CancellationToken.None),
            Is.EqualTo(100));

        await store.WriteRawBatchAsync(
            new[] { Record(101) },
            CancellationToken.None);
        Assert.That(
            await store.GetCheckpointAsync(CancellationToken.None),
            Is.EqualTo(101));
    }

    [Test]
    public async Task WriterDrainsQueueOnDispose()
    {
        var path = Path.Combine(_directory, "writer.duckdb");
        await using (var store = new DuckDbRawMarketDataStore(path))
        await using (var writer = new RawMarketDataWriter(
            store,
            "ctp-test",
            queueCapacity: 20,
            batchSize: 100,
            flushInterval: TimeSpan.FromMinutes(1)))
        {
            for (var index = 1; index <= 5; index++)
            {
                Assert.That(writer.TryWrite(Record(index).Event), Is.True);
            }
        }

        await using var reopened = new DuckDbRawMarketDataStore(path);
        var count = 0;
        await foreach (var record in reopened.ReplayAsync(
            new InstrumentId(10),
            DateTimeOffset.MinValue,
            DateTimeOffset.MaxValue,
            CancellationToken.None))
        {
            count++;
        }

        Assert.That(count, Is.EqualTo(5));
    }

    [Test]
    public async Task WriterRecordsBackpressureDrops()
    {
        var store = new BlockingRawStore();
        var writer = new RawMarketDataWriter(
            store,
            "ctp-test",
            queueCapacity: 1,
            batchSize: 1,
            flushInterval: TimeSpan.FromMinutes(1));
        await store.Opened.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var dropped = 0;
        for (var index = 1; index <= 100; index++)
        {
            if (!writer.TryWrite(Record(index).Event))
            {
                dropped++;
            }
        }

        Assert.That(dropped, Is.GreaterThan(0));
        Assert.That(writer.GetMetrics().Dropped, Is.EqualTo(dropped));
        store.Release.TrySetResult();
        await writer.DisposeAsync();
    }

    [Test]
    public async Task UpsertsMinuteBarRevision()
    {
        var path = Path.Combine(_directory, "bars.duckdb");
        var original = Bar(revision: 0, close: 3080m);
        var revised = original with
        {
            Close = 3081m,
            Revision = 1,
            HasGap = true,
            Quality = DataQuality.Corrected
        };

        await using (var store = new DuckDbRawMarketDataStore(path))
        {
            await store.UpsertMinuteBarsAsync(
                new[] { original },
                CancellationToken.None);
            await store.UpsertMinuteBarsAsync(
                new[] { revised },
                CancellationToken.None);
        }

        await using var reopened = new DuckDbRawMarketDataStore(path);
        var bars = new List<MarketBar>();
        await foreach (var bar in reopened.ReadMinuteBarsAsync(
            original.Instrument,
            original.Start.AddMinutes(-1),
            original.End.AddMinutes(1),
            CancellationToken.None))
        {
            bars.Add(bar);
        }

        Assert.That(bars, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(bars[0].Close, Is.EqualTo(3081m));
            Assert.That(bars[0].Revision, Is.EqualTo(1));
            Assert.That(bars[0].HasGap, Is.True);
            Assert.That(bars[0].Quality, Is.EqualTo(DataQuality.Corrected));
        });
    }

    [Test]
    public async Task RebuildMatchesLiveBarsAndPreservesOtherInstrument()
    {
        var path = Path.Combine(_directory, "rebuild.duckdb");
        var catalog = Catalog();
        var instrument = InstrumentIdFactory.Create(CatalogKey("RB2701"));
        var otherInstrument = InstrumentIdFactory.Create(CatalogKey("RB2702"));
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var end = start.AddMinutes(2);
        var events = new[]
        {
            TradeRecord(instrument, 1, start, 100m, 1_000, 100_000m),
            TradeRecord(instrument, 2, start.AddSeconds(30), 105m, 1_005, 100_525m),
            TradeRecord(instrument, 3, start.AddMinutes(1), 103m, 1_012, 101_260m)
        };
        var liveAggregator = new MinuteBarAggregator(catalog);
        var liveBars = new List<MarketBar>();
        foreach (var record in events)
        {
            if (liveAggregator.TryProcess(record.Event, out var transition) &&
                transition.CompletedBar is { } completed)
            {
                liveBars.Add(completed);
            }
        }

        liveBars.AddRange(liveAggregator.Flush());
        var otherBar = Bar(revision: 0, close: 4000m) with
        {
            Instrument = otherInstrument
        };
        await using (var store = new DuckDbRawMarketDataStore(path))
        {
            await store.WriteRawBatchAsync(events, CancellationToken.None);
            await store.UpsertMinuteBarsAsync(liveBars.ToArray(), CancellationToken.None);
            await store.UpsertMinuteBarsAsync(
                new[] { otherBar },
                CancellationToken.None);
            var result = await new MinuteBarRebuilder(catalog, store, store)
                .RebuildAsync(instrument, start, end, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(result.RawEventsRead, Is.EqualTo(3));
                Assert.That(result.DuplicateEventsSkipped, Is.Zero);
                Assert.That(result.BarsReplaced, Is.EqualTo(2));
            });
        }

        await using var reopened = new DuckDbRawMarketDataStore(path);
        var rebuilt = await ReadBars(reopened, instrument, start, end);
        var preserved = await ReadBars(
            reopened,
            otherInstrument,
            otherBar.Start,
            otherBar.End);

        Assert.That(rebuilt, Has.Count.EqualTo(liveBars.Count));
        Assert.Multiple(() =>
        {
            Assert.That(
                rebuilt.Select(bar => (
                    bar.Start,
                    bar.Open,
                    bar.High,
                    bar.Low,
                    bar.Close,
                    bar.Volume,
                    bar.QuoteVolume,
                    bar.TradeCount)),
                Is.EqualTo(liveBars.Select(bar => (
                    bar.Start,
                    bar.Open,
                    bar.High,
                    bar.Low,
                    bar.Close,
                    bar.Volume,
                    bar.QuoteVolume,
                    bar.TradeCount))));
            Assert.That(rebuilt.All(bar => bar.Revision == 1), Is.True);
            Assert.That(preserved, Has.Count.EqualTo(1));
            Assert.That(preserved[0], Is.EqualTo(otherBar));
        });
    }

    [Test]
    public async Task RebuilderSkipsDuplicateRawEvents()
    {
        var catalog = Catalog();
        var instrument = InstrumentIdFactory.Create(CatalogKey("RB2701"));
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var record = TradeRecord(instrument, 1, start, 100m, 1_000, 100_000m);
        var store = new DuplicateStore(record);
        var result = await new MinuteBarRebuilder(catalog, store, store)
            .RebuildAsync(
                instrument,
                start,
                start.AddMinutes(1),
                CancellationToken.None);

        Assert.That(result.RawEventsRead, Is.EqualTo(2));
        Assert.That(result.DuplicateEventsSkipped, Is.EqualTo(1));
        Assert.That(result.BarsReplaced, Is.EqualTo(1));
    }

    [Test]
    public async Task ReplacesDerivedResolutionWithoutTouchingOtherPeriod()
    {
        var path = Path.Combine(_directory, "derived.duckdb");
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var fiveMinute = Bar(0, 3080m) with
        {
            Resolution = BarResolution.FiveMinutes,
            End = start.AddMinutes(5)
        };
        var fifteenMinute = fiveMinute with
        {
            Resolution = BarResolution.FifteenMinutes,
            End = start.AddMinutes(15)
        };
        await using (var store = new DuckDbRawMarketDataStore(path))
        {
            await store.ReplaceDerivedBarsAsync(
                fiveMinute.Instrument,
                BarResolution.FiveMinutes,
                start,
                start.AddMinutes(15),
                new[] { fiveMinute },
                CancellationToken.None);
            await store.ReplaceDerivedBarsAsync(
                fifteenMinute.Instrument,
                BarResolution.FifteenMinutes,
                start,
                start.AddMinutes(15),
                new[] { fifteenMinute },
                CancellationToken.None);
            await store.ReplaceDerivedBarsAsync(
                fiveMinute.Instrument,
                BarResolution.FiveMinutes,
                start,
                start.AddMinutes(15),
                new[] { fiveMinute with { Revision = 2 } },
                CancellationToken.None);
        }

        await using var reopened = new DuckDbRawMarketDataStore(path);
        var updated = new List<MarketBar>();
        await foreach (var bar in reopened.ReadDerivedBarsAsync(
            fiveMinute.Instrument,
            BarResolution.FiveMinutes,
            start,
            start.AddMinutes(15),
            CancellationToken.None))
        {
            updated.Add(bar);
        }

        var unchanged = new List<MarketBar>();
        await foreach (var bar in reopened.ReadDerivedBarsAsync(
            fifteenMinute.Instrument,
            BarResolution.FifteenMinutes,
            start,
            start.AddMinutes(15),
            CancellationToken.None))
        {
            unchanged.Add(bar);
        }

        Assert.That(updated.Single().Revision, Is.EqualTo(2));
        Assert.That(unchanged.Single().Revision, Is.Zero);
    }

    [Test]
    public async Task RebuildsAllDerivedResolutionsFromRevisedMinutes()
    {
        var path = Path.Combine(_directory, "derived-rebuild.duckdb");
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var minutes = Enumerable.Range(0, 60)
            .Select(index => Bar(1, 3000m + index) with
            {
                Start = start.AddMinutes(index),
                End = start.AddMinutes(index + 1),
                Open = 3000m + index,
                High = 3001m + index,
                Low = 2999m + index,
                Close = 3000m + index,
                QuoteVolume = 3000m + index
            })
            .ToArray();
        await using (var store = new DuckDbRawMarketDataStore(path))
        {
            await store.UpsertMinuteBarsAsync(minutes, CancellationToken.None);
            var rebuilt = await new DerivedBarRebuilder(store, store)
                .RebuildAsync(
                    minutes[0].Instrument,
                    start,
                    start.AddHours(1),
                    CancellationToken.None);
            Assert.That(
                rebuilt.Select(bar => bar.Resolution).Distinct(),
                Is.EquivalentTo(new[]
                {
                    BarResolution.ThreeMinutes,
                    BarResolution.FiveMinutes,
                    BarResolution.FifteenMinutes,
                    BarResolution.ThirtyMinutes,
                    BarResolution.Hour,
                    BarResolution.Day
                }));
        }

        await using var reopened = new DuckDbRawMarketDataStore(path);
        foreach (var resolution in new[]
        {
            BarResolution.ThreeMinutes,
            BarResolution.FiveMinutes,
            BarResolution.FifteenMinutes,
            BarResolution.ThirtyMinutes,
            BarResolution.Hour,
            BarResolution.Day
        })
        {
            var bars = await ReadDerivedBars(
                reopened,
                minutes[0].Instrument,
                resolution,
                start,
                start.AddHours(1));
            Assert.That(bars, Is.Not.Empty, resolution.ToString());
            Assert.That(
                bars.All(bar => bar.Revision == 1),
                Is.True,
                resolution.ToString());
        }
    }

    [Test]
    public async Task RebuildsWholeTradingDayFromStableSessionStart()
    {
        var path = Path.Combine(_directory, "derived-day.duckdb");
        var catalog = Catalog();
        var instrument = InstrumentIdFactory.Create(CatalogKey("RB2701"));
        var tradingDay = new DateOnly(2026, 12, 3);
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            3,
            0,
            TimeSpan.FromHours(8));
        var minutes = Enumerable.Range(0, 2)
            .Select(index => Bar(0, 3000m) with
            {
                Instrument = instrument,
                TradingDay = tradingDay,
                SessionId = "Morning-1",
                Start = start.AddMinutes(index),
                End = start.AddMinutes(index + 1)
            })
            .ToArray();
        await using var store = new DuckDbRawMarketDataStore(path);
        await store.UpsertMinuteBarsAsync(minutes, CancellationToken.None);
        var rebuilder = new DerivedBarRebuilder(store, store, catalog);

        await rebuilder.RebuildTradingDayAsync(
            instrument,
            tradingDay,
            CancellationToken.None);
        await rebuilder.RebuildTradingDayAsync(
            instrument,
            tradingDay,
            CancellationToken.None);

        var fiveMinute = await ReadDerivedBars(
            store,
            instrument,
            BarResolution.FiveMinutes,
            new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 3, 11, 0, 0, TimeSpan.FromHours(8)));

        Assert.That(fiveMinute, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(
                fiveMinute[0].Start,
                Is.EqualTo(new DateTimeOffset(
                    2026,
                    12,
                    3,
                    9,
                    0,
                    0,
                    TimeSpan.FromHours(8))));
            Assert.That(fiveMinute[0].IsComplete, Is.False);
            Assert.That(
                fiveMinute[0].Quality,
                Is.EqualTo(DataQuality.Partial));
        });
    }

    [Test]
    public async Task MinuteBarWriterDrainsAndBuildsDerivedBars()
    {
        var path = Path.Combine(_directory, "minute-writer.duckdb");
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var bars = Enumerable.Range(0, 5)
            .Select(index => Bar(0, 3000m + index) with
            {
                Start = start.AddMinutes(index),
                End = start.AddMinutes(index + 1),
                Open = 3000m + index,
                High = 3001m + index,
                Low = 2999m + index,
                Close = 3000m + index
            })
            .ToArray();
        await using (var store = new DuckDbRawMarketDataStore(path))
        await using (var writer = new MinuteBarWriter(
            store,
            store,
            queueCapacity: 10,
            batchSize: 100,
            flushInterval: TimeSpan.FromMinutes(1)))
        {
            foreach (var bar in bars)
            {
                Assert.That(writer.TryWrite(bar), Is.True);
            }
        }

        await using var reopened = new DuckDbRawMarketDataStore(path);
        var fiveMinute = await ReadDerivedBars(
            reopened,
            bars[0].Instrument,
            BarResolution.FiveMinutes,
            start,
            start.AddMinutes(5));
        Assert.That(fiveMinute, Has.Count.EqualTo(1));
        Assert.That(fiveMinute[0].IsComplete, Is.True);
    }

    [Test]
    public async Task MinuteBarWriterCanSkipLiveDerivedRebuild()
    {
        var path = Path.Combine(_directory, "minute-writer-no-derived.duckdb");
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var bars = Enumerable.Range(0, 5)
            .Select(index => Bar(0, 3000m + index) with
            {
                Start = start.AddMinutes(index),
                End = start.AddMinutes(index + 1),
                Open = 3000m + index,
                High = 3001m + index,
                Low = 2999m + index,
                Close = 3000m + index
            })
            .ToArray();
        await using (var store = new DuckDbRawMarketDataStore(path))
        await using (var writer = new MinuteBarWriter(
            store,
            store,
            queueCapacity: 10,
            batchSize: 100,
            flushInterval: TimeSpan.FromMinutes(1),
            rebuildDerivedBars: false))
        {
            foreach (var bar in bars)
            {
                Assert.That(writer.TryWrite(bar), Is.True);
            }
        }

        await using var reopened = new DuckDbRawMarketDataStore(path);
        var fiveMinute = await ReadDerivedBars(
            reopened,
            bars[0].Instrument,
            BarResolution.FiveMinutes,
            start,
            start.AddMinutes(5));
        Assert.That(fiveMinute, Is.Empty);
    }

    [Test]
    public async Task MinuteBarWriterRebuildsDerivedFromFullStoredRange()
    {
        var path = Path.Combine(_directory, "minute-writer-range.duckdb");
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var bars = Enumerable.Range(0, 10)
            .Select(index => Bar(0, 3000m + index) with
            {
                Start = start.AddMinutes(index),
                End = start.AddMinutes(index + 1),
                Open = 3000m + index,
                High = 3001m + index,
                Low = 2999m + index,
                Close = 3000m + index
            })
            .ToArray();
        await using var store = new DuckDbRawMarketDataStore(path);
        await store.UpsertMinuteBarsAsync(bars, CancellationToken.None);
        await using var writer = new MinuteBarWriter(
            store,
            store,
            queueCapacity: 10,
            batchSize: 1,
            flushInterval: TimeSpan.FromSeconds(1));
        writer.TryWrite(bars[^1] with { Revision = 1 });
        await writer.DisposeAsync();

        var fiveMinute = await ReadDerivedBars(
            store,
            bars[0].Instrument,
            BarResolution.FiveMinutes,
            start,
            start.AddMinutes(5));

        Assert.That(fiveMinute, Has.Count.EqualTo(1));
        Assert.That(fiveMinute[0].Volume, Is.EqualTo(75m));
    }

    [Test]
    public async Task KnownIssue_CheckpointAdvancesOverMissingSequenceGap()
    {
        // Stage 1 复现用例：多分片/丢快照造成序号空洞时，当前 checkpoint 直接取批次最大 sequence。
        var path = Path.Combine(_directory, "sequence-gap.duckdb");
        await using var store = new DuckDbRawMarketDataStore(path, "test", "ctp-test");
        await store.OpenAsync(CancellationToken.None);
        await store.WriteRawBatchAsync(
            new[] { Record(1), Record(3) },
            CancellationToken.None);
        Assert.That(
            await store.GetCheckpointAsync(CancellationToken.None),
            Is.EqualTo(3));
    }

    [Test]
    public async Task PagedReplayEnumerationDoesNotBlockConcurrentRawWrite()
    {
        // MD-01 分页短锁：Replay 枚举暂停在页间时不再持有 _gate，并发 Raw 写入应可完成。
        var path = Path.Combine(_directory, "replay-gate.duckdb");
        await using var store = new DuckDbRawMarketDataStore(path, "test", "ctp-test");
        await store.OpenAsync(CancellationToken.None);
        var records = Enumerable.Range(1, 100).Select(index => Record(index)).ToArray();
        await store.WriteRawBatchAsync(records, CancellationToken.None);
        var start = new DateTimeOffset(2026, 12, 2, 13, 0, 0, TimeSpan.Zero);
        var enumerator = store
            .ReplayAsync(new InstrumentId(10), start, start.AddHours(2), CancellationToken.None)
            .GetAsyncEnumerator();
        Assert.That(await enumerator.MoveNextAsync(), Is.True);
        var writeTask = store
            .WriteRawBatchAsync(new[] { Record(101) }, CancellationToken.None)
            .AsTask();
        await writeTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(writeTask.IsCompleted, Is.True);
        while (await enumerator.MoveNextAsync())
        {
        }

        await enumerator.DisposeAsync();
        Assert.That(
            await store.GetCheckpointAsync(CancellationToken.None),
            Is.EqualTo(101));
    }

    [Test]
    public async Task PagedReplayEnumerationDoesNotBlockCheckpointQuery()
    {
        // MD-01 分页短锁：Replay 页间不持锁，GetCheckpointAsync 不再等待整个 Replay 枚举。
        var path = Path.Combine(_directory, "checkpoint-gate.duckdb");
        await using var store = new DuckDbRawMarketDataStore(path, "test", "ctp-test");
        await store.OpenAsync(CancellationToken.None);
        await store.WriteRawBatchAsync(new[] { Record(1) }, CancellationToken.None);
        var start = new DateTimeOffset(2026, 12, 2, 13, 0, 0, TimeSpan.Zero);
        var enumerator = store
            .ReplayAsync(new InstrumentId(10), start, start.AddHours(2), CancellationToken.None)
            .GetAsyncEnumerator();
        Assert.That(await enumerator.MoveNextAsync(), Is.True);
        var checkpointTask = store.GetCheckpointAsync(CancellationToken.None).AsTask();
        Assert.That(
            await checkpointTask.WaitAsync(TimeSpan.FromSeconds(5)),
            Is.EqualTo(1));
        while (await enumerator.MoveNextAsync())
        {
        }

        await enumerator.DisposeAsync();
    }

    [Test]
    public async Task KnownIssue_CheckpointAdvancesToBatchMaxSequenceWithoutSnapshotCompleteness()
    {
        // Stage 1 复现用例：当前 checkpoint 取批次最大 sequence；仅写入某快照的部分事件也会推进。
        var path = Path.Combine(_directory, "partial-checkpoint.duckdb");
        await using var store = new DuckDbRawMarketDataStore(path, "test", "ctp-test");
        await store.OpenAsync(CancellationToken.None);
        var record = Record(2);
        await store.WriteRawBatchAsync(new[] { record }, CancellationToken.None);
        Assert.That(
            await store.GetCheckpointAsync(CancellationToken.None),
            Is.EqualTo(2));
        await using var reopened = new DuckDbRawMarketDataStore(path, "test", "ctp-test");
        await reopened.OpenAsync(CancellationToken.None);
        Assert.That(
            await reopened.GetCheckpointAsync(CancellationToken.None),
            Is.EqualTo(2));
    }

    [Test]
    public async Task KnownIssue_MultipleDepthEventsWithSameSequenceAndKindFailToPersist()
    {
        // Stage 1 复现用例（D-01 潜在缺陷）：同一快照多个 Depth 事件共享 (Sequence, Kind=Depth)，
        // 与 Raw 表主键 (instrument_id, event_sequence, event_kind) 冲突。
        var path = Path.Combine(_directory, "depth-pk.duckdb");
        await using var store = new DuckDbRawMarketDataStore(path, "test", "ctp-test");
        await store.OpenAsync(CancellationToken.None);
        var time = new DateTimeOffset(2026, 12, 2, 21, 0, 0, TimeSpan.FromHours(8));
        var instrument = new InstrumentId(10);
        var header = new MarketEventHeader(
            instrument,
            time,
            time.ToUniversalTime(),
            7,
            MarketEventKind.Depth,
            "CTP",
            DataQuality.Complete);
        var records = new[]
        {
            new RawMarketDataRecord(
                new MarketDataEnvelope(
                    header,
                    new DepthEvent(DepthSide.Bid, 2, 3078m, 5, DepthOperation.Upsert)),
                SchemaVersion.Current,
                "test",
                "ctp-test"),
            new RawMarketDataRecord(
                new MarketDataEnvelope(
                    header,
                    new DepthEvent(DepthSide.Bid, 3, 3077m, 6, DepthOperation.Upsert)),
                SchemaVersion.Current,
                "test",
                "ctp-test")
        };
        Exception? caught = null;
        try
        {
            await store.WriteRawBatchAsync(records, CancellationToken.None);
        }
        catch (Exception exception)
        {
            caught = exception;
        }

        Assert.That(caught, Is.Not.Null);
        Assert.That(caught!.Message, Does.Contain("PRIMARY KEY"));
    }

    [Test]
    public async Task RawWriterPersistsCompleteSnapshotsAndRecordsMissingGap()
    {
        // MD-02：完整快照组原子持久化；缺失序号在缺口超时后记录缺口并推进连续 checkpoint。
        var path = Path.Combine(_directory, "snapshot-gap.duckdb");
        await using (var store = new DuckDbRawMarketDataStore(path, "test", "ctp-test"))
        await using (var writer = new RawMarketDataWriter(
            store,
            "ctp-test",
            queueCapacity: 20,
            batchSize: 2,
            flushInterval: TimeSpan.FromMilliseconds(50),
            snapshotGapTimeout: TimeSpan.FromMilliseconds(150)))
        {
            Assert.That(writer.TryWrite(SnapshotRecord(1, 0, 2).Event), Is.True);
            Assert.That(writer.TryWrite(SnapshotRecord(1, 1, 2).Event), Is.True);
            Assert.That(writer.TryWrite(SnapshotRecord(3, 0, 2).Event), Is.True);
            Assert.That(writer.TryWrite(SnapshotRecord(3, 1, 2).Event), Is.True);
            await Task.Delay(300);
        }

        await using var reopened = new DuckDbRawMarketDataStore(path, "test", "ctp-test");
        await reopened.OpenAsync(CancellationToken.None);
        Assert.That(
            await reopened.GetCheckpointAsync(CancellationToken.None),
            Is.EqualTo(3));
        var replayed = new List<RawMarketDataRecord>();
        await foreach (var record in reopened.ReplayAsync(
            new InstrumentId(10),
            DateTimeOffset.MinValue,
            DateTimeOffset.MaxValue,
            CancellationToken.None))
        {
            replayed.Add(record);
        }

        Assert.That(replayed, Has.Count.EqualTo(4));
        Assert.That(replayed.Select(record => record.SchemaVersion).Distinct(),
            Is.EqualTo(new[] { 2 }));
    }

    [Test]
    public async Task RawWriterOrdersOutOfOrderSnapshotsBeforeAdvancingCheckpoint()
    {
        var path = Path.Combine(_directory, "snapshot-reorder.duckdb");
        await using (var store = new DuckDbRawMarketDataStore(path, "test", "ctp-test"))
        await using (var writer = new RawMarketDataWriter(
            store,
            "ctp-test",
            queueCapacity: 20,
            batchSize: 10,
            flushInterval: TimeSpan.FromMilliseconds(50),
            snapshotGapTimeout: TimeSpan.FromSeconds(2)))
        {
            Assert.That(writer.TryWrite(SnapshotRecord(2, 0, 1).Event), Is.True);
            await Task.Delay(30);
            Assert.That(writer.TryWrite(SnapshotRecord(1, 0, 1).Event), Is.True);
            await Task.Delay(100);
        }

        await using var reopened = new DuckDbRawMarketDataStore(path, "test", "ctp-test");
        await reopened.OpenAsync(CancellationToken.None);
        Assert.That(
            await reopened.GetCheckpointAsync(CancellationToken.None),
            Is.EqualTo(2));
    }

    private static RawMarketDataRecord SnapshotRecord(
        int sequence,
        int index,
        int count)
    {
        var timestamp = new DateTimeOffset(
            2026,
            12,
            2,
            13,
            30,
            0,
            TimeSpan.Zero).AddSeconds(sequence);
        var kind = index == 0
            ? MarketEventKind.Trade
            : MarketEventKind.InstrumentState;
        var header = new MarketEventHeader(
            new InstrumentId(10),
            timestamp,
            timestamp.AddMilliseconds(1),
            sequence,
            kind,
            "CTP",
            DataQuality.Complete)
        {
            EventIndex = index,
            EventCount = count
        };
        return new RawMarketDataRecord(
            kind == MarketEventKind.Trade
                ? new MarketDataEnvelope(
                    header,
                    new TradeEvent(3080m, 0, 1200, 3_696_000m, TradeDirection.Unknown))
                : new MarketDataEnvelope(
                    header,
                    new InstrumentStateEvent(50_000m, 3050m, 3_200m, 3_000m, TradingStatus.Open)),
            SchemaVersion.Current,
            "test",
            "ctp-test");
    }

    private static RawMarketDataRecord Record(
        long sequence,
        DateTimeOffset? exchangeTime = null)
    {
        var timestamp = exchangeTime ??
            new DateTimeOffset(2026, 12, 2, 13, 30, 0, TimeSpan.Zero);
        var header = new MarketEventHeader(
            new InstrumentId(10),
            timestamp,
            timestamp.AddMilliseconds(1),
            sequence,
            MarketEventKind.Trade,
            "CTP",
            DataQuality.Complete);
        return new RawMarketDataRecord(
            new MarketDataEnvelope(
                header,
                new TradeEvent(3080m, 2, 1200, 3_696_000m, TradeDirection.Buy)),
            SchemaVersion.Current,
            "test",
            "ctp-test");
    }

    private static RawMarketDataRecord TradeRecord(
        InstrumentId instrument,
        long sequence,
        DateTimeOffset timestamp,
        decimal price,
        long cumulativeVolume,
        decimal cumulativeTurnover) =>
        new(
            new MarketDataEnvelope(
                new MarketEventHeader(
                    instrument,
                    timestamp,
                    timestamp.ToUniversalTime(),
                    sequence,
                    MarketEventKind.Trade,
                    "CTP",
                    DataQuality.Complete),
                new TradeEvent(
                    price,
                    0,
                    cumulativeVolume,
                    cumulativeTurnover,
                    TradeDirection.Unknown)),
            SchemaVersion.Current,
            "test",
            "ctp-test");

    private static MarketBar Bar(int revision, decimal close) =>
        new(
            new InstrumentId(10),
            BarResolution.Minute,
            new DateOnly(2026, 12, 3),
            "Morning-1",
            new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 3, 9, 1, 0, TimeSpan.FromHours(8)),
            3075m,
            3082m,
            3074m,
            close,
            15m,
            46_200m,
            3,
            50_000m,
            3050m,
            true,
            true,
            false,
            revision,
            DataQuality.Complete,
            SchemaVersion.Current);

    private sealed class BlockingRawStore : IRawMarketDataStore
    {
        public TaskCompletionSource Opened { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask OpenAsync(CancellationToken cancellationToken)
        {
            Opened.TrySetResult();
            return ValueTask.CompletedTask;
        }

        public async ValueTask WriteRawBatchAsync(
            ReadOnlyMemory<RawMarketDataRecord> events,
            CancellationToken cancellationToken) =>
            await Release.Task.WaitAsync(cancellationToken);

        public IAsyncEnumerable<RawMarketDataRecord> ReplayAsync(
            InstrumentId instrument,
            DateTimeOffset start,
            DateTimeOffset end,
            CancellationToken cancellationToken) =>
            AsyncEnumerable.Empty<RawMarketDataRecord>();

        public ValueTask<long?> GetCheckpointAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<long?>(null);

        public ValueTask CheckpointAsync(CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static InstrumentCatalog Catalog()
    {
        var catalog = new InstrumentCatalog();
        foreach (var symbol in new[] { "RB2701", "RB2702" })
        {
            var key = CatalogKey(symbol);
            catalog.AddOrUpdate(new InstrumentDefinition(
                InstrumentIdFactory.Create(key),
                key,
                1m,
                10m,
                1,
                null,
                null,
                ChinaFuturesSessions.CreateSessions("SHFE", "RB")));
        }

        return catalog;
    }

    private static InstrumentKey CatalogKey(string symbol) =>
        new(
            "CN",
            "SHFE",
            "RB",
            symbol,
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, int.Parse(symbol[^2..]), 15));

    private static async Task<List<MarketBar>> ReadBars(
        IMinuteBarStore store,
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end)
    {
        var bars = new List<MarketBar>();
        await foreach (var bar in store.ReadMinuteBarsAsync(
            instrument,
            start,
            end,
            CancellationToken.None))
        {
            bars.Add(bar);
        }

        return bars;
    }

    private static async Task<List<MarketBar>> ReadDerivedBars(
        IDerivedBarStore store,
        InstrumentId instrument,
        BarResolution resolution,
        DateTimeOffset start,
        DateTimeOffset end)
    {
        var bars = new List<MarketBar>();
        await foreach (var bar in store.ReadDerivedBarsAsync(
            instrument,
            resolution,
            start,
            end,
            CancellationToken.None))
        {
            bars.Add(bar);
        }

        return bars;
    }

    private sealed class DuplicateStore : IRawMarketDataStore, IMinuteBarStore
    {
        private readonly RawMarketDataRecord[] _records;
        private MarketBar[] _bars = [];

        public DuplicateStore(RawMarketDataRecord record)
        {
            _records = [record, record];
        }

        public ValueTask OpenAsync(CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask WriteRawBatchAsync(
            ReadOnlyMemory<RawMarketDataRecord> events,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public async IAsyncEnumerable<RawMarketDataRecord> ReplayAsync(
            InstrumentId instrument,
            DateTimeOffset start,
            DateTimeOffset end,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            foreach (var record in _records)
            {
                yield return record;
            }
        }

        public ValueTask<long?> GetCheckpointAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<long?>(null);

        public ValueTask CheckpointAsync(CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask UpsertMinuteBarsAsync(
            ReadOnlyMemory<MarketBar> bars,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask ReplaceMinuteBarsAsync(
            InstrumentId instrument,
            DateTimeOffset start,
            DateTimeOffset end,
            ReadOnlyMemory<MarketBar> bars,
            CancellationToken cancellationToken)
        {
            _bars = bars.ToArray();
            return ValueTask.CompletedTask;
        }

        public async IAsyncEnumerable<MarketBar> ReadMinuteBarsAsync(
            InstrumentId instrument,
            DateTimeOffset start,
            DateTimeOffset end,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            foreach (var bar in _bars)
            {
                yield return bar;
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
