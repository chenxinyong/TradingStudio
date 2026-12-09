using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Archive.Parquet;

namespace TradingStudio.MarketData.Api;

public sealed class MarketDataArchiveService : IMarketDataArchiveService
{
    private readonly ParquetArchive _archive;

    public MarketDataArchiveService(ParquetArchive archive)
    {
        _archive = archive ?? throw new ArgumentNullException(nameof(archive));
    }

    public async ValueTask<MarketBarListResponse> GetBarsAsync(
        int instrumentId,
        DateOnly tradingDay,
        string resolution,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<BarResolution>(
            resolution,
            ignoreCase: true,
            out var parsedResolution))
        {
            throw new ArgumentException("不支持的 resolution。", nameof(resolution));
        }

        ParquetArchiveCatalog catalog;
        try
        {
            catalog = await _archive.ReadCatalogAsync(cancellationToken);
        }
        catch (IOException)
        {
            throw new KeyNotFoundException(
                "行情归档尚未创建。");
        }

        var entry = catalog.Entries.SingleOrDefault(entry =>
            entry.DataSet == "bars" &&
            entry.InstrumentId == instrumentId &&
            entry.TradingDay == tradingDay &&
            string.Equals(
                entry.Resolution,
                parsedResolution.ToString(),
                StringComparison.Ordinal));
        if (entry is null)
        {
            throw new KeyNotFoundException("未找到请求的归档分区。");
        }

        if (!await _archive.VerifyEntryAsync(entry, cancellationToken))
        {
            throw new InvalidOperationException(
                "归档分区校验失败。");
        }

        var bars = await _archive.ReadBarsAsync(
            entry.RelativePath,
            cancellationToken);
        var start = bars.Count == 0
            ? DateTimeOffset.MinValue
            : bars[0].Start;
        var end = bars.Count == 0
            ? DateTimeOffset.MinValue
            : bars[^1].End;
        return new MarketBarListResponse(
            instrumentId,
            parsedResolution.ToString(),
            start,
            end,
            bars.Select(MarketDataQueryService.ToResponse).ToArray());
    }
}
