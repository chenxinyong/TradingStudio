using System.Runtime.CompilerServices;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Archive.Parquet;
using NUnit.Framework;

namespace TradingStudio.MarketData.Archive.Parquet.Tests;

public sealed class LiveTickArchiverTests
{
    private string _root = null!;
    private InstrumentId _instrumentId;
    private MarketInstrument _instrument = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Lake.Tests",
            Guid.NewGuid().ToString("N"));
        _instrumentId = new InstrumentId(42);
        _instrument = new MarketInstrument(
            _instrumentId,
            "CN",
            "SHFE",
            "RB",
            "RB2701",
            SecurityType.Future,
            "CNY",
            new DateOnly(2027, 1, 15),
            null,
            null,
            DateTimeOffset.UtcNow);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Test]
    public async Task ProjectsSnapshotsIntoLivePartitionAndCoverage()
    {
        var time1 = new DateTimeOffset(
            2026, 12, 16, 9, 0, 0, 500, TimeSpan.FromHours(8));
        var time2 = time1.AddSeconds(1);
        var records = new[]
        {
            Record(time1, 1, new TradeEvent(3500m, 0, 10, 35_000m, TradeDirection.Unknown)),
            Record(time1, 1, new QuoteEvent(3499m, 5, 3501m, 7)),
            Record(time1, 1, new InstrumentStateEvent(100m, 3480m, 3800m, 3200m, TradingStatus.Open)),
            Record(time2, 2, new TradeEvent(3502m, 0, 12, 42_004m, TradeDirection.Unknown)),
            Record(time2, 2, new QuoteEvent(3501m, 8, 3502m, 9))
        };
        var store = new FakeStore(_instrument, records);
        var archiver = new LiveTickArchiver(store, store, _root);
        var tradingDay = new DateOnly(2026, 12, 16);

        var entries = await archiver.ArchiveAsync(
            tradingDay,
            time1.AddHours(-1),
            time2.AddHours(1),
            "live",
            "SHFE",
            CancellationToken.None);

        Assert.That(entries, Has.Count.EqualTo(1));
        var entry = entries[0];
        var rows = await archiver.Store.ReadAsync(
            entry.RelativePath,
            CancellationToken.None);
        var catalog = await CoverageCatalogStore.LoadAsync(
            _root,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(entry.RelativePath, Is.EqualTo(
                "ticks/source=live/exchange=SHFE/trading_day=2026-12-16/ticks.parquet"));
            Assert.That(entry.RowCount, Is.EqualTo(2));
            Assert.That(entry.InstrumentCount, Is.EqualTo(1));
            Assert.That(rows, Has.Count.EqualTo(2));
            Assert.That(rows[0].InstrumentId, Is.EqualTo(42));
            Assert.That(rows[0].TradingDay, Is.EqualTo("2026-12-16"));
            Assert.That(rows[0].BusinessDate, Is.EqualTo("2026-12-16"));
            Assert.That(rows[0].LastPrice, Is.EqualTo(3500m));
            Assert.That(rows[0].Volume, Is.EqualTo(10));
            Assert.That(rows[0].BidPrice1, Is.EqualTo(3499m));
            Assert.That(rows[0].AskSize1, Is.EqualTo(7));
            Assert.That(rows[0].OpenInterest, Is.EqualTo(100m));
            Assert.That(rows[0].PrevSettlement, Is.EqualTo(3480m));
            Assert.That(rows[1].Sequence, Is.EqualTo(2));
            Assert.That(rows[1].LastPrice, Is.EqualTo(3502m));
            Assert.That(catalog.Entries, Has.Count.EqualTo(1));
            Assert.That(catalog.Entries[0].Sha256, Is.EqualTo(entry.Sha256));
        });
        Assert.That(
            await archiver.Store.VerifyAsync(entry, CancellationToken.None),
            Is.True);
    }

    [Test]
    public async Task WriteAsyncMergesExistingPartitionRows()
    {
        var store = new HistoricalTickParquetStore(_root);
        var day = new DateOnly(2026, 12, 17);
        var nightRow = TestRow(1, 42, day, new DateTime(
            2026, 12, 16, 13, 0, 0, DateTimeKind.Utc));
        var dayRow = TestRow(2, 42, day, new DateTime(
            2026, 12, 17, 5, 0, 0, DateTimeKind.Utc));

        await store.WriteAsync("live", "SHFE", day, [nightRow]);
        var entry = await store.WriteAsync("live", "SHFE", day, [dayRow]);

        var rows = await store.ReadAsync(entry.RelativePath);
        Assert.Multiple(() =>
        {
            Assert.That(entry.RowCount, Is.EqualTo(2));
            Assert.That(rows, Has.Count.EqualTo(2));
            Assert.That(rows[0].Sequence, Is.EqualTo(1));
            Assert.That(rows[1].Sequence, Is.EqualTo(2));
        });
        Assert.That(await store.VerifyAsync(entry), Is.True);
    }

    [Test]
    public async Task NormalizesEmptyDepthAndMapsSourceQualityFlags()
    {
        var time = new DateTimeOffset(
            2026, 12, 16, 9, 0, 0, TimeSpan.FromHours(8));
        var records = new[]
        {
            Make(
                time,
                1,
                MarketEventKind.Trade,
                new TradeEvent(3500m, 0, 0, null, TradeDirection.Unknown),
                DataQuality.Partial)
        };
        var store = new FakeStore(_instrument, records);
        var archiver = new LiveTickArchiver(store, store, _root);

        var entries = await archiver.ArchiveAsync(
            new DateOnly(2026, 12, 16),
            time.AddHours(-1),
            time.AddHours(1),
            "live",
            "SHFE",
            CancellationToken.None);
        var rows = await archiver.Store.ReadAsync(entries[0].RelativePath);

        Assert.Multiple(() =>
        {
            Assert.That(rows[0].BidPrice1, Is.EqualTo(0m));
            Assert.That(rows[0].BidSize1, Is.EqualTo(0L));
            Assert.That(rows[0].AskPrice5, Is.EqualTo(0m));
            Assert.That(rows[0].AskSize5, Is.EqualTo(0L));
            Assert.That(rows[0].Turnover, Is.EqualTo(0m));
            Assert.That(
                rows[0].QualityFlags,
                Is.EqualTo((int)TickQualityFlags.SourcePartial));
        });
    }

    [Test]
    public async Task WriteReplacementReplacesExistingPartition()
    {
        var store = new HistoricalTickParquetStore(_root);
        var day = new DateOnly(2026, 12, 17);
        var original = TestRow(1, 42, day, new DateTime(
            2026, 12, 16, 13, 0, 0, DateTimeKind.Utc));
        await store.WriteAsync("live", "SHFE", day, [original]);
        var replacement = TestRow(2, 43, day, new DateTime(
            2026, 12, 16, 13, 0, 1, DateTimeKind.Utc));

        var entry = await store.WriteReplacementAsync(
            "live",
            "SHFE",
            day,
            [replacement]);
        var rows = await store.ReadAsync(entry.RelativePath);

        Assert.Multiple(() =>
        {
            Assert.That(entry.RowCount, Is.EqualTo(1));
            Assert.That(rows, Has.Count.EqualTo(1));
            Assert.That(rows[0].InstrumentId, Is.EqualTo(43));
        });
        Assert.That(await store.VerifyAsync(entry), Is.True);
    }

    private static HistoricalTickRow TestRow(
        long sequence,
        long instrumentId,
        DateOnly tradingDay,
        DateTime exchangeTimeUtc) =>
        new()
        {
            InstrumentId = instrumentId,
            TradingDay = tradingDay.ToString("yyyy-MM-dd"),
            BusinessDate = tradingDay.ToString("yyyy-MM-dd"),
            Exchange = "SHFE",
            Product = "RB",
            Symbol = "RB2701",
            SourceSymbol = "rb2701",
            Source = "live",
            Sequence = sequence,
            ExchangeTimeUtc = exchangeTimeUtc,
            ReceiveTimeUtc = exchangeTimeUtc.AddMilliseconds(20)
        };

    private RawMarketDataRecord Record(
        DateTimeOffset time,
        long sequence,
        TradeEvent trade) =>
        Make(time, sequence, MarketEventKind.Trade, trade);

    private RawMarketDataRecord Record(
        DateTimeOffset time,
        long sequence,
        QuoteEvent quote) =>
        Make(time, sequence, MarketEventKind.Quote, quote);

    private RawMarketDataRecord Record(
        DateTimeOffset time,
        long sequence,
        InstrumentStateEvent state) =>
        Make(time, sequence, MarketEventKind.InstrumentState, state);

    private RawMarketDataRecord Make<T>(
        DateTimeOffset time,
        long sequence,
        MarketEventKind kind,
        T payload,
        DataQuality quality = DataQuality.Complete)
    {
        var header = new MarketEventHeader(
            _instrumentId,
            time,
            time.AddMilliseconds(20),
            sequence,
            kind,
            "CTP",
            quality);
        var envelope = payload switch
        {
            TradeEvent trade => new MarketDataEnvelope(header, trade),
            QuoteEvent quote => new MarketDataEnvelope(header, quote),
            InstrumentStateEvent state => new MarketDataEnvelope(header, state),
            _ => throw new ArgumentOutOfRangeException(nameof(payload))
        };
        return new RawMarketDataRecord(envelope, 1, "test", "test");
    }

    private sealed class FakeStore(
        MarketInstrument instrument,
        IReadOnlyList<RawMarketDataRecord> records)
        : IInstrumentStore, IRawMarketDataStore
    {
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
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var record in records)
            {
                if (record.Event.Header.Instrument == instrument &&
                    record.Event.Header.ExchangeTime >= start &&
                    record.Event.Header.ExchangeTime < end)
                {
                    yield return record;
                }
            }

            await Task.CompletedTask;
        }

        public ValueTask<long?> GetCheckpointAsync(
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<long?>(0);

        public ValueTask CheckpointAsync(CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask UpsertInstrumentsAsync(
            IReadOnlyCollection<InstrumentDefinition> instruments,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask<IReadOnlyList<MarketInstrument>> ReadInstrumentsAsync(
            string? exchange,
            string? product,
            string? symbol,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<MarketInstrument>>(
                [instrument]);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
