using TradingStudio.MarketData.Archive.Parquet;
using NUnit.Framework;

namespace TradingStudio.MarketData.Archive.Parquet.Tests;

public sealed class CoverageCatalogTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.CoverageCatalog.Tests",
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
    public async Task ConcurrentWritersPreserveAllEntries()
    {
        const int writerCount = 8;
        const int entriesPerWriter = 5;
        var baseDay = new DateOnly(2026, 12, 1);

        var writers = Enumerable.Range(0, writerCount)
            .Select(writer => Task.Run(async () =>
            {
                for (var index = 0; index < entriesPerWriter; index++)
                {
                    var day = baseDay.AddDays(
                        (writer * entriesPerWriter) + index);
                    await CoverageCatalogStore.UpsertAsync(
                        _root,
                        [Entry(day, writer * 100 + index)],
                        CancellationToken.None);
                }
            }))
            .ToArray();
        await Task.WhenAll(writers);

        var catalog = await CoverageCatalogStore.LoadAsync(
            _root,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(
                catalog.Entries,
                Has.Count.EqualTo(writerCount * entriesPerWriter));
            Assert.That(
                catalog.Entries
                    .Select(entry => entry.TradingDay)
                    .Distinct()
                    .Count(),
                Is.EqualTo(writerCount * entriesPerWriter));
        });
    }

    [Test]
    public async Task UpsertReplacesExistingKeyAndIsIdempotent()
    {
        var day = new DateOnly(2026, 12, 18);
        await CoverageCatalogStore.UpsertAsync(
            _root,
            [Entry(day, 10)],
            CancellationToken.None);
        await CoverageCatalogStore.UpsertAsync(
            _root,
            [Entry(day, 20)],
            CancellationToken.None);

        var catalog = await CoverageCatalogStore.LoadAsync(
            _root,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(catalog.Entries, Has.Count.EqualTo(1));
            Assert.That(catalog.Entries[0].RowCount, Is.EqualTo(20));
        });
    }

    [Test]
    public async Task UpsertWaitsForExternalLockAndHonorsCancellation()
    {
        var lockPath = CoverageCatalogStore.GetLockPath(_root);
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);

        using var holder = new FileStream(
            lockPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(150));
        OperationCanceledException? canceled = null;
        try
        {
            await CoverageCatalogStore.UpsertAsync(
                _root,
                [Entry(new DateOnly(2026, 12, 18), 10)],
                cancellation.Token);
        }
        catch (OperationCanceledException exception)
        {
            canceled = exception;
        }

        Assert.That(canceled, Is.Not.Null);
        var catalog = await CoverageCatalogStore.LoadAsync(
            _root,
            CancellationToken.None);
        Assert.That(catalog.Entries, Is.Empty);
    }

    private static CoverageEntry Entry(DateOnly day, int sequence)
    {
        var tradingDay = day.ToString("yyyy-MM-dd");
        var time = new DateTimeOffset(
            day.Year,
            day.Month,
            day.Day,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        return new CoverageEntry(
            "live",
            "SHFE",
            tradingDay,
            "ticks",
            $"ticks/source=live/exchange=SHFE/trading_day={tradingDay}/ticks.parquet",
            sequence,
            sequence * 10L,
            new string('a', 64),
            1,
            time,
            time.AddHours(6),
            1,
            time);
    }
}
