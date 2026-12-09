using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Consumer;

namespace TradingStudio.MarketData.Api;

public sealed class MarketDataQueryService : IMarketDataQueryService
{
    private readonly IMarketDataConsumer _consumer;

    public MarketDataQueryService(IMarketDataConsumer consumer)
    {
        _consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
    }

    public async ValueTask<MarketBarListResponse> GetBarsAsync(
        int instrumentId,
        string resolution,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        if (instrumentId <= 0)
        {
            throw new ArgumentException(
                "instrumentId 必须为正数。",
                nameof(instrumentId));
        }

        if (!Enum.TryParse<BarResolution>(
            resolution,
            ignoreCase: true,
            out var parsedResolution))
        {
            throw new ArgumentException(
                $"不支持的 resolution“{resolution}”。",
                nameof(resolution));
        }

        var bars = await _consumer.GetBarsAsync(
            new InstrumentId(instrumentId),
            parsedResolution,
            start,
            end,
            cancellationToken);
        return new MarketBarListResponse(
            instrumentId,
            parsedResolution.ToString(),
            start,
            end,
            bars.Select(ToResponse).ToArray());
    }

    public static MarketBarResponse ToResponse(MarketBar bar) =>
        new(
            bar.Instrument.Value,
            bar.Resolution.ToString(),
            bar.TradingDay,
            bar.SessionId,
            bar.Start,
            bar.End,
            bar.Open,
            bar.High,
            bar.Low,
            bar.Close,
            bar.Volume,
            bar.QuoteVolume,
            bar.TradeCount,
            bar.OpenInterest,
            bar.SettlementPrice,
            bar.IsComplete,
            bar.IsRegularSession,
            bar.HasGap,
            bar.Revision,
            bar.Quality.ToString(),
            bar.SchemaVersion);
}
