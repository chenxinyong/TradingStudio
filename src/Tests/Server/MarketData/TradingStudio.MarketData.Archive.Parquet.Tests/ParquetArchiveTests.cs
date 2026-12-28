using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Archive.Parquet;
using NUnit.Framework;

namespace TradingStudio.MarketData.Archive.Parquet.Tests;

public sealed class ParquetArchiveTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Archive.Tests",
            Guid.NewGuid().ToString("N"));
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
    public async Task RawArchiveRoundTripsAllNeutralEventKinds()
    {
        var archive = new ParquetArchive(_root);
        var records = new[]
        {
            Raw(
                1,
                MarketEventKind.Trade,
                new TradeEvent(100m, 2, 120, 12_000m, TradeDirection.Buy)),
            Raw(
                2,
                MarketEventKind.Quote,
                new QuoteEvent(99m, 5, 101m, 4)),
            Raw(
                3,
                MarketEventKind.Depth,
                new DepthEvent(DepthSide.Bid, 1, 99m, 5, DepthOperation.Upsert)),
            Raw(
                4,
                MarketEventKind.InstrumentState,
                new InstrumentStateEvent(
                    50_000m,
                    98m,
                    110m,
                    90m,
                    TradingStatus.Open))
        };

        var entry = await archive.WriteRawAsync(
            new DateOnly(2026, 12, 3),
            records,
            CancellationToken.None);
        var restored = await archive.ReadRawAsync(
            entry.RelativePath,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(restored.Select(record => record.Event.Header.Kind),
                Is.EqualTo(records.Select(record => record.Event.Header.Kind)));
            Assert.That(restored, Is.EqualTo(records));
            Assert.That(entry.RelativePath, Does.Contain("trading_day=2026-12-03"));
            Assert.That(entry.RelativePath, Does.Contain("instrument_id=42"));
            Assert.That(entry.SchemaVersion, Is.EqualTo(1));
            Assert.That(entry.RowCount, Is.EqualTo(4));
            Assert.That(entry.Sha256, Has.Length.EqualTo(64));
        });
        Assert.That(await archive.VerifyAsync(CancellationToken.None), Is.True);
    }

    [Test]
    public async Task BarArchiveGroupsByResolutionAndTradingDay()
    {
        var archive = new ParquetArchive(_root);
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var bars = new[]
        {
            Bar(start, BarResolution.Minute),
            Bar(start.AddMinutes(1), BarResolution.Minute),
            Bar(start, BarResolution.FiveMinutes)
        };

        var entries = await archive.WriteBarsAsync(bars, CancellationToken.None);
        var catalog = await archive.ReadCatalogAsync(CancellationToken.None);

        Assert.That(entries, Has.Count.EqualTo(2));
        Assert.That(catalog.Entries, Has.Count.EqualTo(2));
        foreach (var entry in entries)
        {
            var restored = await archive.ReadBarsAsync(
                entry.RelativePath,
                CancellationToken.None);
            Assert.That(
                restored,
                Is.EqualTo(bars.Where(bar => bar.Resolution.ToString() ==
                    entry.Resolution)));
        }
    }

    [Test]
    public async Task VerificationDetectsCorruption()
    {
        var archive = new ParquetArchive(_root);
        var entry = await archive.WriteRawAsync(
            new DateOnly(2026, 12, 3),
            [Raw(
                1,
                MarketEventKind.Trade,
                new TradeEvent(100m, 1, 120, 12_000m, TradeDirection.Unknown))],
            CancellationToken.None);
        var path = Path.Combine(
            _root,
            entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        File.AppendAllText(path, "corruption");

        Assert.That(await archive.VerifyAsync(CancellationToken.None), Is.False);
    }

    [Test]
    public async Task KnownIssue_RewritingPartitionSilentlyOverwritesExistingArchive()
    {
        // Stage 1 复现用例：当前 WriteRawAsync 对已存在分区直接覆盖（File.Move overwrite:true），
        // 未拒绝覆盖已有有效归档；MD-04 归档状态机改造后应更新本用例。
        var archive = new ParquetArchive(_root);
        var tradingDay = new DateOnly(2026, 12, 3);
        var first = Raw(
            1,
            MarketEventKind.Trade,
            new TradeEvent(100m, 1, 10, 1_000m, TradeDirection.Buy));
        var firstEntry = await archive.WriteRawAsync(
            tradingDay,
            new[] { first },
            CancellationToken.None);
        var second = Raw(
            2,
            MarketEventKind.Trade,
            new TradeEvent(200m, 1, 20, 2_000m, TradeDirection.Buy));
        var secondEntry = await archive.WriteRawAsync(
            tradingDay,
            new[] { second },
            CancellationToken.None);
        Assert.That(secondEntry.RelativePath, Is.EqualTo(firstEntry.RelativePath));
        var restored = await archive.ReadRawAsync(
            secondEntry.RelativePath,
            CancellationToken.None);
        Assert.That(restored, Has.Count.EqualTo(1));
        Assert.That(restored[0].Event.Trade!.Value.Price, Is.EqualTo(200m));
    }

    [Test]
    public async Task KnownIssue_MissingCatalogIsNotRecoveredFromExistingFiles()
    {
        // Stage 1 复现用例：Parquet 文件仍存在但 catalog 丢失时，没有启动一致性扫描/恢复。
        var archive = new ParquetArchive(_root);
        await archive.WriteRawAsync(
            new DateOnly(2026, 12, 3),
            new[]
            {
                Raw(
                    1,
                    MarketEventKind.Trade,
                    new TradeEvent(100m, 1, 10, 1_000m, TradeDirection.Buy))
            },
            CancellationToken.None);
        File.Delete(Path.Combine(_root, "archive-catalog.json"));
        var reopened = new ParquetArchive(_root);
        Exception? caught = null;
        try
        {
            await reopened.VerifyAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            caught = exception;
        }

        Assert.That(caught, Is.InstanceOf<FileNotFoundException>());
    }

    [Test]
    public void PublicArchiveSchemaContainsNoVendorOrLeanFields()
    {
        var rawProperties = typeof(ParquetRawEventRow)
            .GetProperties()
            .Select(property => property.Name)
            .ToArray();
        var barProperties = typeof(ParquetBarRow)
            .GetProperties()
            .Select(property => property.Name)
            .ToArray();

        Assert.That(
            rawProperties.Concat(barProperties).Where(name =>
                name.Contains("Lean", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Ctp", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Ftdc", StringComparison.OrdinalIgnoreCase)),
            Is.Empty);
    }

    private static RawMarketDataRecord Raw(
        long sequence,
        MarketEventKind kind,
        TradeEvent trade) =>
        Raw(sequence, new MarketDataEnvelope(Header(kind, sequence), trade));

    private static RawMarketDataRecord Raw(
        long sequence,
        MarketEventKind kind,
        QuoteEvent quote) =>
        Raw(sequence, new MarketDataEnvelope(Header(kind, sequence), quote));

    private static RawMarketDataRecord Raw(
        long sequence,
        MarketEventKind kind,
        DepthEvent depth) =>
        Raw(sequence, new MarketDataEnvelope(Header(kind, sequence), depth));

    private static RawMarketDataRecord Raw(
        long sequence,
        MarketEventKind kind,
        InstrumentStateEvent state) =>
        Raw(sequence, new MarketDataEnvelope(Header(kind, sequence), state));

    private static RawMarketDataRecord Raw(
        long sequence,
        MarketDataEnvelope marketEvent) =>
        new(
            marketEvent,
            1,
            "test-writer",
            "neutral-source");

    private static MarketEventHeader Header(
        MarketEventKind kind,
        long sequence)
    {
        var time = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8)).AddSeconds(sequence);
        return new MarketEventHeader(
            new InstrumentId(42),
            time,
            time.ToUniversalTime(),
            sequence,
            kind,
            "exchange-feed",
            DataQuality.Complete);
    }

    private static MarketBar Bar(
        DateTimeOffset start,
        BarResolution resolution) =>
        new(
            new InstrumentId(42),
            resolution,
            new DateOnly(2026, 12, 3),
            "Morning-1",
            start,
            start.AddMinutes(1),
            100m,
            101m,
            99m,
            100m,
            3m,
            300m,
            3,
            50_000m,
            98m,
            true,
            true,
            false,
            0,
            DataQuality.Complete,
            1);
}
