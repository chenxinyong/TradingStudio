using TradingStudio.MarketData.Archive.Parquet;
using NUnit.Framework;

namespace TradingStudio.MarketData.Api.Tests;

public sealed class MarketDataArchiveServiceTests
{
    [Test]
    public void MissingArchiveIsReportedAsNotFound()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Api.Tests",
            Guid.NewGuid().ToString("N"));
        var service = new MarketDataArchiveService(
            new ParquetArchive(path));

        Assert.ThrowsAsync<KeyNotFoundException>(async () =>
            await service.GetBarsAsync(
                42,
                new DateOnly(2026, 12, 3),
                "FiveMinutes",
                CancellationToken.None));
    }
}
