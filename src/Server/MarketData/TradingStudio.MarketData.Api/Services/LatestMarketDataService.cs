using System.Globalization;
using Microsoft.Extensions.Options;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Api.Push;
using TradingStudio.MarketData.Consumer;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Api;

/// <summary>
/// 从 MarketPushService 的最新快照缓存组装 /api/v1/ticks/latest 响应。
/// 仅在实时 Worker 进程内存在最新快照；独立 API 无实时行情时返回 409 data_not_ready。
/// </summary>
public sealed class LatestMarketDataService : ILatestMarketDataService
{
    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);

    private readonly MarketPushService _pushService;
    private readonly IMarketDataConsumer _consumer;
    private readonly MarketCalendarProvider _calendarProvider;
    private readonly HistoricalApiOptions _options;
    private readonly TimeProvider _timeProvider;

    public LatestMarketDataService(
        MarketPushService pushService,
        IMarketDataConsumer consumer,
        MarketCalendarProvider calendarProvider,
        IOptions<HistoricalApiOptions> options,
        TimeProvider timeProvider)
    {
        _pushService = pushService ??
            throw new ArgumentNullException(nameof(pushService));
        _consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
        _calendarProvider = calendarProvider ??
            throw new ArgumentNullException(nameof(calendarProvider));
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _timeProvider = timeProvider ??
            throw new ArgumentNullException(nameof(timeProvider));
    }

    public async ValueTask<MarketLatestTicksResponse> GetLatestAsync(
        string? instrumentIds,
        int depth,
        CancellationToken cancellationToken)
    {
        if (depth is not (0 or 1 or 5))
        {
            throw InvalidQuery("depth 仅支持 0、1、5。");
        }

        var ids = ParseInstrumentIds(instrumentIds);
        if (ids.Length == 0)
        {
            throw InvalidQuery("必须提供 instrumentIds，例如 instrumentIds=42,43。");
        }

        if (ids.Length > _options.MaxInstrumentsPerLatest)
        {
            throw InvalidQuery(
                $"instrumentIds 最多 {_options.MaxInstrumentsPerLatest} 个。");
        }

        var ticks = _pushService.GetLatest(ids);
        if (ticks.Count == 0)
        {
            throw new MarketDataApiException(
                StatusCodes.Status409Conflict,
                "data_not_ready",
                "实时最新快照不可用：未连接到实时行情或尚无 Tick。");
        }

        var instruments = await LoadInstrumentsAsync(cancellationToken);
        MarketCalendarSnapshot? calendar = null;
        try
        {
            calendar = await _calendarProvider.LoadAsync(cancellationToken);
        }
        catch (MarketDataApiException)
        {
            calendar = null;
        }

        ITradingCalendar? tradingCalendar = calendar is null
            ? null
            : new TradingCalendar(calendar.TradingDays, calendar.NightSessionClosed);
        var responses = new List<MarketTickSnapshotResponse>(ticks.Count);
        string? latestTradingDay = null;
        foreach (var tick in ticks)
        {
            instruments.TryGetValue(tick.InstrumentId, out var instrument);
            var businessDate = DateOnly.FromDateTime(
                DateTimeOffset.FromUnixTimeMilliseconds(tick.ExchangeTimeUnixMs)
                    .ToOffset(ChinaOffset).DateTime);
            var tradingDay = ResolveTradingDay(
                instrument,
                tick.ExchangeTimeUnixMs,
                tradingCalendar,
                businessDate);
            var response = ToResponse(tick, instrument, tradingDay, businessDate, depth);
            responses.Add(response);
            var dayText = response.TradingDay;
            if (latestTradingDay is null ||
                string.CompareOrdinal(dayText, latestTradingDay) > 0)
            {
                latestTradingDay = dayText;
            }
        }

        var now = _timeProvider.GetUtcNow().ToOffset(ChinaOffset);
        return new MarketLatestTicksResponse(
            now,
            latestTradingDay ?? now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            responses);
    }

    private async ValueTask<Dictionary<int, MarketInstrument>> LoadInstrumentsAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var instruments = await _consumer.GetInstrumentsAsync(
                exchange: null,
                product: null,
                symbol: null,
                cancellationToken);
            var map = new Dictionary<int, MarketInstrument>(instruments.Count);
            foreach (var instrument in instruments)
            {
                map[instrument.Id.Value] = instrument;
            }

            return map;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }

    private static DateOnly ResolveTradingDay(
        MarketInstrument? instrument,
        long exchangeTimeUnixMs,
        ITradingCalendar? calendar,
        DateOnly businessDate)
    {
        if (calendar is null ||
            instrument is null ||
            string.IsNullOrWhiteSpace(instrument.Exchange) ||
            string.IsNullOrWhiteSpace(instrument.Product))
        {
            return businessDate;
        }

        try
        {
            var sessions = ChinaFuturesSessions.Create(
                instrument.Exchange,
                instrument.Product,
                calendar);
            var exchangeTime = DateTimeOffset
                .FromUnixTimeMilliseconds(exchangeTimeUnixMs)
                .ToOffset(ChinaOffset);
            if (sessions.TryResolve(exchangeTime, out var match))
            {
                return match.TradingDay;
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException)
        {
        }

        return businessDate;
    }

    private static MarketTickSnapshotResponse ToResponse(
        MarketTickDto tick,
        MarketInstrument? instrument,
        DateOnly tradingDay,
        DateOnly businessDate,
        int depth)
    {
        var quality = 0;
        if ((tick.Flags & MarketTickFlags.Stale) != 0)
        {
            quality |= (int)TickQualityFlags.SourcePartial;
        }

        if ((tick.Flags & MarketTickFlags.Corrected) != 0)
        {
            quality |= (int)TickQualityFlags.SourceCorrected;
        }

        return new MarketTickSnapshotResponse(
            tick.InstrumentId,
            instrument?.Exchange ?? string.Empty,
            instrument?.Product ?? string.Empty,
            instrument?.Symbol ?? string.Empty,
            tradingDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTimeOffset.FromUnixTimeMilliseconds(tick.ExchangeTimeUnixMs)
                .ToOffset(ChinaOffset),
            DateTimeOffset.FromUnixTimeMilliseconds(tick.ReceiveTimeUnixMs)
                .ToOffset(ChinaOffset),
            tick.Sequence,
            "live",
            tick.LastPrice,
            tick.Volume,
            tick.Turnover,
            tick.OpenInterest,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            BuildLevels(tick, depth, bid: true),
            BuildLevels(tick, depth, bid: false),
            quality,
            1);
    }

    private static MarketDepthLevelResponse[] BuildLevels(
        MarketTickDto tick,
        int depth,
        bool bid)
    {
        if (depth == 0)
        {
            return [];
        }

        if (depth == 1)
        {
            return
            [
                bid
                    ? new MarketDepthLevelResponse(tick.BidPrice1 ?? 0m, tick.BidSize1 ?? 0)
                    : new MarketDepthLevelResponse(tick.AskPrice1 ?? 0m, tick.AskSize1 ?? 0)
            ];
        }

        var source = bid ? tick.Bids : tick.Asks;
        var levels = new MarketDepthLevelResponse[5];
        for (var index = 0; index < 5; index++)
        {
            var level = source is not null && index < source.Count
                ? source[index]
                : null;
            levels[index] = level is null
                ? new MarketDepthLevelResponse(0m, 0)
                : new MarketDepthLevelResponse(level.Price, level.Size);
        }

        return levels;
    }

    private static int[] ParseInstrumentIds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var ids = new SortedSet<int>();
        foreach (var part in value.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(
                    part,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var id) ||
                id <= 0)
            {
                throw InvalidQuery($"instrumentIds 包含无效 ID：{part}。");
            }

            ids.Add(id);
        }

        return ids.ToArray();
    }

    private static MarketDataApiException InvalidQuery(string detail) =>
        new(
            StatusCodes.Status400BadRequest,
            "invalid_query",
            detail);
}
