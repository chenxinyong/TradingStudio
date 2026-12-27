using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TradingStudio.MarketData.Archive.Parquet;
using TradingStudio.MarketData.Persistence.DuckDB;

namespace TradingStudio.MarketData.Api;

/// <summary>
/// 基于统一 Tick 数据湖（Parquet + coverage.json）的只读历史查询服务。
/// SQL 由 Persistence.DuckDB 的只读查询存储执行，API 层负责参数校验、路由与契约映射。
/// </summary>
public sealed class HistoricalMarketDataQueryService : IHistoricalMarketDataQueryService
{
    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);
    private static readonly string[] RequiredExchanges = ["CZCE", "DCE", "INE", "SHFE"];
    private static readonly DateOnly GfexFirstTradingDay = new(2022, 12, 22);

    private static readonly string[] SupportedResolutions =
    [
        "Minute",
        "ThreeMinutes",
        "FiveMinutes",
        "FifteenMinutes",
        "ThirtyMinutes",
        "Hour"
    ];

    private static readonly JsonSerializerOptions CalendarJsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly HistoricalApiOptions _options;
    private readonly DuckDbHistoricalLakeQueryStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly string _lakeRoot;
    private readonly string _calendarDirectory;
    private readonly SemaphoreSlim _catalogGate = new(1, 1);
    private readonly SemaphoreSlim _calendarGate = new(1, 1);
    private readonly ConcurrentDictionary<string, IReadOnlyList<MarketInstrumentV1Response>>
        _instrumentCache = new(StringComparer.Ordinal);
    private volatile CachedCatalog? _catalog;
    private volatile CachedCalendar? _calendar;

    public HistoricalMarketDataQueryService(
        IOptions<HistoricalApiOptions> options,
        DuckDbHistoricalLakeQueryStore store,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _options = options.Value;
        _store = store;
        _timeProvider = timeProvider;
        ArgumentException.ThrowIfNullOrWhiteSpace(_options.LakeRoot);
        _lakeRoot = Path.GetFullPath(_options.LakeRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(_options.CalendarPath);
        _calendarDirectory = Path.IsPathRooted(_options.CalendarPath)
            ? Path.GetFullPath(_options.CalendarPath)
            : Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                _options.CalendarPath));
    }

    public async ValueTask<CapabilitiesResponse> GetCapabilitiesAsync(
        CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeout(cancellationToken);
        var catalog = await LoadCatalogAsync(timeout.Token);
        var entries = catalog.Entries
            .Where(entry => IsTickEntry(entry))
            .ToArray();
        var grouped = entries
            .GroupBy(entry => entry.Source, StringComparer.OrdinalIgnoreCase)
            .Select(group => new CapabilitySourceResponse(
                group.Key,
                group.Key.Equals("jinshuyuan", StringComparison.OrdinalIgnoreCase)
                    ? "history"
                    : group.Key.Equals("live", StringComparison.OrdinalIgnoreCase)
                        ? "live"
                        : "history",
                group.Min(entry => entry.TradingDay) ?? string.Empty,
                group.Max(entry => entry.TradingDay) ?? string.Empty,
                5,
                group.Count(),
                group.Sum(entry => entry.RowCount)))
            .OrderBy(item => SourceRank(item.Name))
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var now = _timeProvider.GetUtcNow().ToOffset(ChinaOffset);
        return new CapabilitiesResponse(
            1,
            now,
            now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            grouped,
            SupportedResolutions,
            new CapabilitiesLimitsResponse(
                _options.MaxTickPageSize,
                200,
                200,
                _options.MaxDepthFiveRangeDays));
    }

    public async ValueTask<TradingCalendarResponse> GetCalendarAsync(
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeout(cancellationToken);
        var calendar = await LoadCalendarAsync(timeout.Token);
        var coveredFrom = calendar.TradingDays[0];
        var coveredTo = calendar.TradingDays[^1];
        var requestedFrom = from ?? (to.HasValue
            ? new DateOnly(to.Value.Year, 1, 1)
            : coveredFrom);
        var requestedTo = to ?? (from.HasValue
            ? new DateOnly(from.Value.Year, 12, 31)
            : coveredTo);
        if (requestedFrom > requestedTo)
        {
            throw InvalidQuery("from 必须早于或等于 to。");
        }

        var spanDays = requestedTo.DayNumber - requestedFrom.DayNumber + 1;
        if (spanDays > _options.MaxCalendarRangeDays)
        {
            throw new MarketDataApiException(
                StatusCodes.Status400BadRequest,
                "range_too_large",
                $"日历查询范围不能超过 {_options.MaxCalendarRangeDays} 天。");
        }

        if (requestedFrom < coveredFrom || requestedTo > coveredTo)
        {
            throw InvalidQuery(
                $"请求日期超出已加载交易日历覆盖范围 " +
                $"[{coveredFrom:yyyy-MM-dd}..{coveredTo:yyyy-MM-dd}]。");
        }

        var tradingDays = calendar.TradingDays
            .Where(day => day >= requestedFrom && day <= requestedTo)
            .Select(day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .ToArray();
        var nightClosed = calendar.NightSessionClosed
            .Where(day => day >= requestedFrom && day <= requestedTo)
            .Select(day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .ToArray();
        return new TradingCalendarResponse(
            1,
            calendar.Timezone,
            requestedFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            requestedTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            coveredFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            coveredTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            tradingDays,
            nightClosed,
            calendar.Sources,
            calendar.ReviewedAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    public async ValueTask<IReadOnlyList<MarketInstrumentV1Response>> GetInstrumentsAsync(
        DateOnly? tradingDay,
        string? source,
        string? exchange,
        string? product,
        string? symbol,
        CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeout(cancellationToken);
        var normalizedSource = NormalizeSource(source);
        var catalog = await LoadCatalogAsync(timeout.Token);
        var selected = SelectLatestOrDayEntries(catalog, normalizedSource, tradingDay);
        if (selected.Entries.Count == 0)
        {
            return [];
        }

        var resolvedSource = selected.ResolvedSource;
        var selectedDay = tradingDay
            ?? DateOnly.ParseExact(
                selected.Day!,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture);
        var dayText = selectedDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var cacheKey = string.Join(
            '|',
            catalog.UpdatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture),
            resolvedSource,
            dayText);
        if (!_instrumentCache.TryGetValue(cacheKey, out var instruments))
        {
            var paths = ResolvePaths(selected.Entries);
            if (paths.Count == 0)
            {
                return [];
            }

            var rows = await _store.QueryInstrumentsAsync(paths, timeout.Token);
            instruments = rows
                .Select(row => new MarketInstrumentV1Response(
                    row.InstrumentId,
                    "CN",
                    row.Exchange,
                    row.Product,
                    row.Symbol,
                    row.SourceSymbol,
                    "Future",
                    "CNY",
                    dayText,
                    resolvedSource))
                .ToArray();
            _instrumentCache[cacheKey] = instruments;
        }

        IEnumerable<MarketInstrumentV1Response> filtered = instruments;
        if (!string.IsNullOrWhiteSpace(exchange))
        {
            filtered = filtered.Where(item =>
                item.Exchange.Equals(exchange.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(product))
        {
            filtered = filtered.Where(item =>
                item.Product.Equals(product.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(symbol))
        {
            filtered = filtered.Where(item =>
                item.Symbol.Equals(symbol.Trim(), StringComparison.OrdinalIgnoreCase) ||
                item.SourceSymbol.Equals(symbol.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        return filtered.ToArray();
    }

    public async ValueTask<CoverageResponse> GetCoverageAsync(
        DateOnly? from,
        DateOnly? to,
        string? source,
        long? instrumentId,
        string? exchange,
        string? symbol,
        CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeout(cancellationToken);
        if (from.HasValue && to.HasValue && from.Value > to.Value)
        {
            throw InvalidQuery("from 必须早于或等于 to。");
        }

        var normalizedSource = NormalizeSource(source);
        var catalog = await LoadCatalogAsync(timeout.Token);
        var selected = SelectEntriesForDateRange(catalog, normalizedSource, from, to);
        var requestedInstrument = instrumentId.HasValue ||
            !string.IsNullOrWhiteSpace(exchange) ||
            !string.IsNullOrWhiteSpace(symbol);
        if (!requestedInstrument)
        {
            return BuildCatalogCoverage(selected, normalizedSource, from, to);
        }

        if (instrumentId.HasValue && instrumentId.Value <= 0)
        {
            throw InvalidQuery("instrumentId 必须为正数。");
        }

        if (!instrumentId.HasValue &&
            (string.IsNullOrWhiteSpace(exchange) || string.IsNullOrWhiteSpace(symbol)))
        {
            throw InvalidQuery("必须提供 instrumentId，或同时提供 exchange 和 symbol。");
        }

        var paths = ResolvePaths(selected.Entries);
        if (paths.Count == 0)
        {
            return new CoverageResponse(
                instrumentId,
                normalizedSource,
                normalizedSource,
                from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                []);
        }

        var resolvedInstrumentId = instrumentId
            ?? await ResolveInstrumentAsync(
                paths,
                exchange,
                symbol,
                timeout.Token);
        var rows = await _store.QueryInstrumentCoverageAsync(
            paths,
            resolvedInstrumentId,
            exchange,
            timeout.Token);
        var days = new List<CoverageDayResponse>(rows.Count);
        var usedSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            usedSources.Add(row.Source);
            days.Add(new CoverageDayResponse(
                row.TradingDay,
                row.Source,
                [row.Exchange],
                row.TickCount,
                null,
                FromUnixMilliseconds(row.FirstMs),
                FromUnixMilliseconds(row.LastMs),
                true,
                row.QualityFlags));
        }

        return new CoverageResponse(
            resolvedInstrumentId,
            normalizedSource,
            ResolveSourceLabel(normalizedSource, usedSources),
            from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            days);
    }

    public async ValueTask<MarketTickPageResponse> GetTicksAsync(
        long? instrumentId,
        string? exchange,
        string? symbol,
        DateOnly? tradingDay,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? source,
        int depth,
        int? limit,
        string? cursor,
        string? order,
        CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeout(cancellationToken);
        ValidateInstrumentInput(instrumentId, exchange, symbol);
        ValidateDayOrRange(tradingDay, from, to);
        if (depth is not (0 or 1 or 5))
        {
            throw InvalidQuery("depth 仅支持 0、1、5。");
        }

        var normalizedOrder = string.IsNullOrWhiteSpace(order)
            ? "asc"
            : order.Trim().ToLowerInvariant();
        if (normalizedOrder is not ("asc" or "desc"))
        {
            throw InvalidQuery("order 仅支持 asc 或 desc。");
        }

        var pageSize = limit ?? _options.DefaultTickPageSize;
        if (pageSize <= 0)
        {
            throw InvalidQuery("limit 必须为正数。");
        }

        if (pageSize > _options.MaxTickPageSize)
        {
            throw new MarketDataApiException(
                StatusCodes.Status413PayloadTooLarge,
                "page_size_exceeded",
                $"limit 不能超过 {_options.MaxTickPageSize}。");
        }

        var normalizedSource = NormalizeSource(source);
        var catalog = await LoadCatalogAsync(timeout.Token);
        var selected = SelectEntriesForTicks(
            catalog,
            normalizedSource,
            tradingDay,
            from,
            to);
        var distinctDays = selected.Entries
            .Select(entry => entry.TradingDay)
            .Distinct(StringComparer.Ordinal)
            .Count();
        if (distinctDays > _options.MaxTickRangeDays)
        {
            throw new MarketDataApiException(
                StatusCodes.Status400BadRequest,
                "range_too_large",
                $"查询范围超过 {_options.MaxTickRangeDays} 个交易日，请缩小范围。");
        }

        if (depth == 5 && distinctDays > _options.MaxDepthFiveRangeDays)
        {
            throw new MarketDataApiException(
                StatusCodes.Status400BadRequest,
                "range_too_large",
                $"depth=5 单次查询最多跨 {_options.MaxDepthFiveRangeDays} 个交易日。");
        }

        var paths = ResolvePaths(selected.Entries);
        if (paths.Count == 0)
        {
            await ThrowIfTodayDataNotReadyAsync(
                normalizedSource,
                tradingDay,
                from,
                to,
                timeout.Token);
            return EmptyTickPage(
                instrumentId ?? 0,
                tradingDay,
                normalizedSource,
                selected.ResolvedSource);
        }

        var resolvedInstrumentId = instrumentId
            ?? await ResolveInstrumentAsync(
                paths,
                exchange,
                symbol,
                timeout.Token);
        var cursorValue = string.IsNullOrWhiteSpace(cursor)
            ? null
            : TickCursorCodec.Decode(cursor);
        if (cursorValue is not null &&
            (cursorValue.Order != normalizedOrder ||
             cursorValue.InstrumentId != resolvedInstrumentId))
        {
            throw new MarketDataApiException(
                StatusCodes.Status400BadRequest,
                "invalid_cursor",
                "游标与当前查询条件不匹配。");
        }

        var rows = await _store.QueryTicksAsync(
            paths,
            resolvedInstrumentId,
            tradingDay,
            from?.ToUnixTimeMilliseconds(),
            to?.ToUnixTimeMilliseconds(),
            depth,
            pageSize + 1,
            normalizedOrder,
            cursorValue is null
                ? null
                : new LakeTickCursor(
                    cursorValue.TradingDay,
                    cursorValue.ExchangeMs,
                    cursorValue.InstrumentId,
                    cursorValue.Sequence),
            timeout.Token);
        var hasMore = rows.Count > pageSize;
        var count = Math.Min(rows.Count, pageSize);
        var ticks = new List<MarketTickSnapshotResponse>(count);
        for (var index = 0; index < count; index++)
        {
            ticks.Add(ToResponse(rows[index]));
        }

        TickCursor? lastCursor = null;
        if (hasMore && rows.Count > 0)
        {
            var last = rows[count - 1];
            lastCursor = new TickCursor(
                normalizedOrder,
                last.InstrumentId,
                last.TradingDay,
                last.ExchangeMs,
                last.Sequence);
        }

        return new MarketTickPageResponse(
            1,
            resolvedInstrumentId,
            tradingDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            normalizedSource,
            selected.ResolvedSource,
            lastCursor is not null ? TickCursorCodec.Encode(lastCursor) : null,
            hasMore,
            ticks);
    }

    public async ValueTask<MarketBarV1ListResponse> GetBarsAsync(
        long? instrumentId,
        string? exchange,
        string? symbol,
        DateOnly? tradingDay,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? resolution,
        string? source,
        int? limit,
        CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeout(cancellationToken);
        ValidateInstrumentInput(instrumentId, exchange, symbol);
        ValidateDayOrRange(tradingDay, from, to);
        var (canonicalResolution, minutes) = ParseResolution(resolution);
        var maxBars = _options.MaxBarCount;
        var requestedBars = limit ?? maxBars;
        if (requestedBars <= 0)
        {
            throw InvalidQuery("limit 必须为正数。");
        }

        if (requestedBars > _options.MaxBarCount)
        {
            throw new MarketDataApiException(
                StatusCodes.Status413PayloadTooLarge,
                "page_size_exceeded",
                $"K 线数量不能超过 {_options.MaxBarCount}。");
        }

        var normalizedSource = NormalizeSource(source);
        var catalog = await LoadCatalogAsync(timeout.Token);
        var selected = SelectEntriesForTicks(
            catalog,
            normalizedSource,
            tradingDay,
            from,
            to);
        var distinctDays = selected.Entries
            .Select(entry => entry.TradingDay)
            .Distinct(StringComparer.Ordinal)
            .Count();
        if (distinctDays > _options.MaxBarsRangeDays)
        {
            throw new MarketDataApiException(
                StatusCodes.Status400BadRequest,
                "range_too_large",
                $"K 线查询范围超过 {_options.MaxBarsRangeDays} 个交易日，请缩小范围。");
        }

        var paths = ResolvePaths(selected.Entries);
        if (paths.Count == 0)
        {
            await ThrowIfTodayDataNotReadyAsync(
                normalizedSource,
                tradingDay,
                from,
                to,
                timeout.Token);
            return EmptyBarList(
                instrumentId ?? 0,
                tradingDay,
                from,
                to,
                normalizedSource,
                selected.ResolvedSource,
                canonicalResolution);
        }

        var resolvedInstrumentId = instrumentId
            ?? await ResolveInstrumentAsync(
                paths,
                exchange,
                symbol,
                timeout.Token);
        var bucketMs = (long)minutes * 60_000L;
        var rows = await _store.QueryBarsAsync(
            paths,
            resolvedInstrumentId,
            tradingDay,
            from?.ToUnixTimeMilliseconds(),
            to?.ToUnixTimeMilliseconds(),
            bucketMs,
            maxBars + 1,
            timeout.Token);
        if (rows.Count > maxBars)
        {
            throw new MarketDataApiException(
                StatusCodes.Status413PayloadTooLarge,
                "page_size_exceeded",
                "K 线数量超过限制，请缩小查询范围或使用源数据导出。");
        }

        var bars = new List<HistoricalMarketBarResponse>(
            Math.Min(rows.Count, requestedBars));
        foreach (var row in rows)
        {
            if (bars.Count >= requestedBars)
            {
                break;
            }

            bars.Add(new HistoricalMarketBarResponse(
                resolvedInstrumentId,
                canonicalResolution,
                row.TradingDay,
                null,
                FromUnixMilliseconds(row.BucketMs),
                FromUnixMilliseconds(row.BucketMs + bucketMs),
                row.Open,
                row.High,
                row.Low,
                row.Close,
                row.Volume,
                row.QuoteVolume,
                row.TradeCount,
                row.OpenInterest,
                row.SettlementPrice,
                true,
                true,
                false,
                0,
                "Complete",
                1));
        }

        var start = bars.Count > 0
            ? bars[0].Start
            : tradingDay.HasValue
                ? ToChinaStartOfDay(tradingDay.Value)
                : from!.Value.ToOffset(ChinaOffset);
        var end = bars.Count > 0
            ? bars[^1].End
            : tradingDay.HasValue
                ? ToChinaStartOfDay(tradingDay.Value.AddDays(1))
                : to!.Value.ToOffset(ChinaOffset);
        return new MarketBarV1ListResponse(
            resolvedInstrumentId,
            normalizedSource,
            selected.ResolvedSource,
            canonicalResolution,
            tradingDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            start,
            end,
            bars);
    }

    private static MarketTickSnapshotResponse ToResponse(LakeTickRow row) =>
        new(
            row.InstrumentId,
            row.Exchange,
            row.Product,
            row.Symbol,
            row.TradingDay,
            row.BusinessDate,
            FromUnixMilliseconds(row.ExchangeMs),
            FromUnixMilliseconds(row.ReceiveMs),
            row.Sequence,
            row.Source,
            row.LastPrice,
            row.Volume,
            row.Turnover,
            row.OpenInterest,
            row.Open,
            row.High,
            row.Low,
            row.PrevClose,
            row.PrevSettlement,
            row.Settlement,
            row.UpperLimit,
            row.LowerLimit,
            row.AveragePrice,
            row.Bids
                .Select(level => new MarketDepthLevelResponse(level.Price, level.Size))
                .ToArray(),
            row.Asks
                .Select(level => new MarketDepthLevelResponse(level.Price, level.Size))
                .ToArray(),
            row.QualityFlags,
            row.SchemaVersion);

    private CoverageResponse BuildCatalogCoverage(
        SelectedEntries selected,
        string requestedSource,
        DateOnly? from,
        DateOnly? to)
    {
        var grouped = selected.Entries
            .GroupBy(entry => (entry.TradingDay, Source: entry.Source))
            .Select(group =>
            {
                var exchanges = group
                    .Select(entry => entry.Exchange)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(exchange => exchange, StringComparer.Ordinal)
                    .ToArray();
                var day = DateOnly.ParseExact(
                    group.Key.TradingDay,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture);
                var complete = IsCompleteDay(group.Key.Source, day, exchanges);
                return new CoverageDayResponse(
                    group.Key.TradingDay,
                    group.Key.Source,
                    exchanges,
                    group.Sum(entry => entry.RowCount),
                    group.Sum(entry => entry.ByteCount),
                    group.Min(entry => entry.FirstExchangeTime).ToOffset(ChinaOffset),
                    group.Max(entry => entry.LastExchangeTime).ToOffset(ChinaOffset),
                    complete,
                    null);
            })
            .OrderBy(item => item.TradingDay, StringComparer.Ordinal)
            .ThenBy(item => item.Source, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new CoverageResponse(
            null,
            requestedSource,
            selected.ResolvedSource,
            from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            grouped);
    }

    private static bool IsCompleteDay(
        string source,
        DateOnly tradingDay,
        IReadOnlyList<string> exchanges)
    {
        if (source.Equals("live", StringComparison.OrdinalIgnoreCase))
        {
            return exchanges.Count > 0;
        }

        var required = new HashSet<string>(
            RequiredExchanges,
            StringComparer.OrdinalIgnoreCase);
        if (tradingDay >= GfexFirstTradingDay)
        {
            required.Add("GFEX");
        }

        return required.All(exchange =>
            exchanges.Contains(exchange, StringComparer.OrdinalIgnoreCase));
    }

    private SelectedEntries SelectLatestOrDayEntries(
        CoverageCatalog catalog,
        string normalizedSource,
        DateOnly? tradingDay)
    {
        if (tradingDay.HasValue)
        {
            return SelectEntriesForDateRange(
                catalog,
                normalizedSource,
                tradingDay.Value,
                tradingDay.Value);
        }

        var days = catalog.Entries
            .Where(IsTickEntry)
            .Select(entry => entry.TradingDay)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(day => day, StringComparer.Ordinal);
        foreach (var dayText in days)
        {
            var day = DateOnly.ParseExact(
                dayText,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture);
            var selected = SelectEntriesForDateRange(
                catalog,
                normalizedSource,
                day,
                day);
            if (selected.Entries.Count > 0)
            {
                return selected with { Day = dayText };
            }
        }

        return new SelectedEntries([], normalizedSource, null);
    }

    private SelectedEntries SelectEntriesForTicks(
        CoverageCatalog catalog,
        string normalizedSource,
        DateOnly? tradingDay,
        DateTimeOffset? from,
        DateTimeOffset? to)
    {
        if (tradingDay.HasValue)
        {
            return SelectEntriesForDateRange(
                catalog,
                normalizedSource,
                tradingDay.Value,
                tradingDay.Value);
        }

        var entries = catalog.Entries
            .Where(entry =>
                IsTickEntry(entry) &&
                entry.LastExchangeTime >= from!.Value &&
                entry.FirstExchangeTime < to!.Value)
            .ToList();
        return ResolveEntries(entries, normalizedSource);
    }

    private SelectedEntries SelectEntriesForDateRange(
        CoverageCatalog catalog,
        string normalizedSource,
        DateOnly? from,
        DateOnly? to)
    {
        var entries = catalog.Entries
            .Where(entry =>
            {
                if (!IsTickEntry(entry))
                {
                    return false;
                }

                var day = DateOnly.ParseExact(
                    entry.TradingDay,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture);
                return (!from.HasValue || day >= from.Value) &&
                    (!to.HasValue || day <= to.Value);
            })
            .ToList();
        return ResolveEntries(entries, normalizedSource);
    }

    private SelectedEntries ResolveEntries(
        IReadOnlyList<CoverageEntry> entries,
        string normalizedSource)
    {
        if (normalizedSource is "live" or "jinshuyuan")
        {
            var selected = entries
                .Where(entry => entry.Source.Equals(
                    normalizedSource,
                    StringComparison.OrdinalIgnoreCase))
                .OrderBy(entry => entry.TradingDay, StringComparer.Ordinal)
                .ThenBy(entry => entry.Exchange, StringComparer.Ordinal)
                .ToList();
            return new SelectedEntries(selected, normalizedSource, null);
        }

        var priorities = _options.SourcePriority
            .Where(source => !string.IsNullOrWhiteSpace(source))
            .Select(source => source.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (priorities.Length == 0)
        {
            priorities = ["jinshuyuan", "live"];
        }

        var selectedEntries = new List<CoverageEntry>();
        var usedSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dayGroup in entries
            .GroupBy(entry => entry.TradingDay, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            foreach (var source in priorities)
            {
                var sourceEntries = dayGroup
                    .Where(entry => entry.Source.Equals(
                        source,
                        StringComparison.OrdinalIgnoreCase))
                    .OrderBy(entry => entry.Exchange, StringComparer.Ordinal)
                    .ToArray();
                if (sourceEntries.Length == 0)
                {
                    continue;
                }

                selectedEntries.AddRange(sourceEntries);
                usedSources.Add(source);
                break;
            }
        }

        return new SelectedEntries(
            selectedEntries,
            ResolveSourceLabel(normalizedSource, usedSources),
            null);
    }

    private static string ResolveSourceLabel(
        string normalizedSource,
        IReadOnlySet<string> usedSources) =>
        usedSources.Count switch
        {
            0 => normalizedSource,
            1 => usedSources.First(),
            _ => "mixed"
        };

    private async ValueTask<long> ResolveInstrumentAsync(
        IReadOnlyList<string> paths,
        string? exchange,
        string? symbol,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(exchange) || string.IsNullOrWhiteSpace(symbol))
        {
            throw InvalidQuery("必须提供 instrumentId，或同时提供 exchange 和 symbol。");
        }

        var resolved = await _store.ResolveInstrumentAsync(
            paths,
            exchange.Trim(),
            symbol.Trim(),
            cancellationToken);
        return resolved ?? throw new MarketDataApiException(
            StatusCodes.Status404NotFound,
            "instrument_not_found",
            $"未找到合约 {exchange}/{symbol}。",
            "未找到合约");
    }

    private List<string> ResolvePaths(IReadOnlyList<CoverageEntry> entries)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.RelativePath))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(
                Path.Combine(
                    _lakeRoot,
                    entry.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (File.Exists(fullPath) && seen.Add(fullPath))
            {
                paths.Add(fullPath);
            }
        }

        return paths;
    }

    private async ValueTask<CoverageCatalog> LoadCatalogAsync(
        CancellationToken cancellationToken)
    {
        var path = CoverageCatalogStore.GetPath(_lakeRoot);
        if (!File.Exists(path))
        {
            return new CoverageCatalog(1, DateTimeOffset.MinValue, []);
        }

        var info = new FileInfo(path);
        var cached = _catalog;
        if (cached is not null &&
            cached.LastWriteUtc == info.LastWriteTimeUtc &&
            cached.Length == info.Length)
        {
            return cached.Catalog;
        }

        await _catalogGate.WaitAsync(cancellationToken);
        try
        {
            info.Refresh();
            if (_catalog is not null &&
                _catalog.LastWriteUtc == info.LastWriteTimeUtc &&
                _catalog.Length == info.Length)
            {
                return _catalog.Catalog;
            }

            var catalog = await CoverageCatalogStore.LoadAsync(
                _lakeRoot,
                cancellationToken);
            _catalog = new CachedCatalog(
                info.LastWriteTimeUtc,
                info.Length,
                catalog);
            return catalog;
        }
        finally
        {
            _catalogGate.Release();
        }
    }

    private CancellationTokenSource CreateTimeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.QueryTimeoutSeconds));
        return timeout;
    }

    private static bool IsTickEntry(CoverageEntry entry) =>
        entry != null &&
        string.Equals(entry.DataSet, "ticks", StringComparison.OrdinalIgnoreCase) &&
        entry.TradingDay.Length == 10;

    private int SourceRank(string source)
    {
        for (var index = 0; index < _options.SourcePriority.Length; index++)
        {
            if (_options.SourcePriority[index].Equals(
                source,
                StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return int.MaxValue;
    }

    private static string NormalizeSource(string? source)
    {
        var value = string.IsNullOrWhiteSpace(source)
            ? "auto"
            : source.Trim().ToLowerInvariant();
        if (value is not ("auto" or "history" or "live" or "jinshuyuan"))
        {
            throw InvalidQuery($"不支持的 source“{source}”。");
        }

        return value;
    }

    private static void ValidateInstrumentInput(
        long? instrumentId,
        string? exchange,
        string? symbol)
    {
        if (instrumentId.HasValue)
        {
            if (instrumentId.Value <= 0)
            {
                throw InvalidQuery("instrumentId 必须为正数。");
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(exchange) || string.IsNullOrWhiteSpace(symbol))
        {
            throw InvalidQuery("必须提供 instrumentId，或同时提供 exchange 和 symbol。");
        }
    }

    private static void ValidateDayOrRange(
        DateOnly? tradingDay,
        DateTimeOffset? from,
        DateTimeOffset? to)
    {
        if (tradingDay.HasValue)
        {
            if (from.HasValue || to.HasValue)
            {
                throw InvalidQuery("tradingDay 与 from/to 不能同时使用。");
            }

            return;
        }

        if (!from.HasValue || !to.HasValue)
        {
            throw InvalidQuery("必须提供 tradingDay，或同时提供 from 和 to。");
        }

        if (from.Value >= to.Value)
        {
            throw InvalidQuery("from 必须早于 to。");
        }
    }

    private static (string Canonical, int Minutes) ParseResolution(string? resolution)
    {
        var value = resolution?.Trim().ToLowerInvariant() ?? string.Empty;
        return value switch
        {
            "minute" or "1m" => ("Minute", 1),
            "threeminutes" or "3m" => ("ThreeMinutes", 3),
            "fiveminutes" or "5m" => ("FiveMinutes", 5),
            "fifteenminutes" or "15m" => ("FifteenMinutes", 15),
            "thirtyminutes" or "30m" => ("ThirtyMinutes", 30),
            "hour" or "sixtyminutes" or "60m" or "1h" => ("Hour", 60),
            _ => throw InvalidQuery(
                $"不支持的 resolution“{resolution}”，支持 {string.Join(',', SupportedResolutions)}。")
        };
    }

    private async ValueTask<CachedCalendar> LoadCalendarAsync(
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_calendarDirectory))
        {
            throw new MarketDataApiException(
                StatusCodes.Status503ServiceUnavailable,
                "calendar_unavailable",
                $"交易日历目录不存在：{_calendarDirectory}。");
        }

        var files = Directory
            .EnumerateFiles(_calendarDirectory, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        if (files.Length == 0)
        {
            throw new MarketDataApiException(
                StatusCodes.Status503ServiceUnavailable,
                "calendar_unavailable",
                $"交易日历目录没有 JSON 文件：{_calendarDirectory}。");
        }

        var lastWriteUtc = files.Max(File.GetLastWriteTimeUtc);
        var cached = _calendar;
        if (cached is not null &&
            string.Equals(cached.Directory, _calendarDirectory, StringComparison.Ordinal) &&
            cached.LastWriteUtc == lastWriteUtc &&
            cached.FileCount == files.Length)
        {
            return cached;
        }

        await _calendarGate.WaitAsync(cancellationToken);
        try
        {
            cached = _calendar;
            if (cached is not null &&
                string.Equals(cached.Directory, _calendarDirectory, StringComparison.Ordinal) &&
                cached.LastWriteUtc == lastWriteUtc &&
                cached.FileCount == files.Length)
            {
                return cached;
            }

            var tradingDays = new SortedSet<DateOnly>();
            var nightClosed = new SortedSet<DateOnly>();
            var sources = new List<string>();
            string? timezone = null;
            DateOnly? reviewedAt = null;
            foreach (var file in files)
            {
                CalendarDocument? document;
                try
                {
                    var json = await File.ReadAllTextAsync(file, cancellationToken);
                    document = JsonSerializer.Deserialize<CalendarDocument>(
                        json,
                        CalendarJsonOptions);
                }
                catch (JsonException exception)
                {
                    throw new MarketDataApiException(
                        StatusCodes.Status503ServiceUnavailable,
                        "calendar_unavailable",
                        $"交易日历文件无效：{Path.GetFileName(file)}：{exception.Message}");
                }

                if (document?.TradingDays is null || document.TradingDays.Length == 0)
                {
                    continue;
                }

                foreach (var day in document.TradingDays)
                {
                    tradingDays.Add(day);
                }

                if (document.NightSessionClosed is not null)
                {
                    foreach (var day in document.NightSessionClosed)
                    {
                        nightClosed.Add(day);
                    }
                }

                if (!string.IsNullOrWhiteSpace(document.Timezone))
                {
                    timezone ??= document.Timezone;
                }

                if (document.Sources is not null)
                {
                    sources.AddRange(document.Sources.Where(
                        source => !string.IsNullOrWhiteSpace(source)));
                }

                if (document.ReviewedAt.HasValue &&
                    (!reviewedAt.HasValue || document.ReviewedAt > reviewedAt))
                {
                    reviewedAt = document.ReviewedAt;
                }
            }

            if (tradingDays.Count == 0)
            {
                throw new MarketDataApiException(
                    StatusCodes.Status503ServiceUnavailable,
                    "calendar_unavailable",
                    $"交易日历目录没有有效交易日：{_calendarDirectory}。");
            }

            var loaded = new CachedCalendar(
                _calendarDirectory,
                lastWriteUtc,
                files.Length,
                timezone ?? "Asia/Shanghai",
                tradingDays.ToArray(),
                nightClosed.ToArray(),
                sources.Distinct(StringComparer.Ordinal).ToArray(),
                reviewedAt);
            _calendar = loaded;
            return loaded;
        }
        finally
        {
            _calendarGate.Release();
        }
    }

    private async ValueTask ThrowIfTodayDataNotReadyAsync(
        string normalizedSource,
        DateOnly? tradingDay,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        if (normalizedSource is not ("auto" or "live"))
        {
            return;
        }

        var now = _timeProvider.GetUtcNow().ToOffset(ChinaOffset);
        var today = DateOnly.FromDateTime(now.DateTime);
        var currentTradingDay = today;
        try
        {
            var calendar = await LoadCalendarAsync(cancellationToken);
            var isTradingDay = Array.BinarySearch(calendar.TradingDays, today) >= 0;
            if (now.TimeOfDay >= new TimeSpan(20, 45, 0) &&
                isTradingDay &&
                Array.BinarySearch(calendar.NightSessionClosed, today) < 0)
            {
                var index = Array.BinarySearch(calendar.TradingDays, today);
                if (index >= 0 && index + 1 < calendar.TradingDays.Length)
                {
                    currentTradingDay = calendar.TradingDays[index + 1];
                }
            }
        }
        catch (MarketDataApiException)
        {
            currentTradingDay = today;
        }

        bool requestedToday;
        if (tradingDay.HasValue)
        {
            requestedToday = tradingDay.Value == currentTradingDay;
        }
        else if (from.HasValue && to.HasValue)
        {
            var dayStart = ToChinaStartOfDay(today);
            var dayEnd = ToChinaStartOfDay(today.AddDays(1));
            requestedToday = from.Value < dayEnd && to.Value > dayStart;
        }
        else
        {
            requestedToday = false;
        }

        if (!requestedToday)
        {
            return;
        }

        throw new MarketDataApiException(
            StatusCodes.Status409Conflict,
            "data_not_ready",
            "当日实时 Tick 尚未归档；请改用 /api/v1/ticks/latest 或 SignalR，或等待收盘归档后查询。");
    }

    private MarketTickPageResponse EmptyTickPage(
        long instrumentId,
        DateOnly? tradingDay,
        string requestedSource,
        string resolvedSource) =>
        new(
            1,
            instrumentId,
            tradingDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            requestedSource,
            resolvedSource,
            null,
            false,
            []);

    private static MarketBarV1ListResponse EmptyBarList(
        long instrumentId,
        DateOnly? tradingDay,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string requestedSource,
        string resolvedSource,
        string resolution)
    {
        var start = tradingDay.HasValue
            ? ToChinaStartOfDay(tradingDay.Value)
            : from!.Value.ToOffset(ChinaOffset);
        var end = tradingDay.HasValue
            ? ToChinaStartOfDay(tradingDay.Value.AddDays(1))
            : to!.Value.ToOffset(ChinaOffset);
        return new MarketBarV1ListResponse(
            instrumentId,
            requestedSource,
            resolvedSource,
            resolution,
            tradingDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            start,
            end,
            []);
    }

    private static MarketDataApiException InvalidQuery(string detail) =>
        new(
            StatusCodes.Status400BadRequest,
            "invalid_query",
            detail);

    private static DateTimeOffset FromUnixMilliseconds(long milliseconds) =>
        DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToOffset(ChinaOffset);

    private static DateTimeOffset ToChinaStartOfDay(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), ChinaOffset);

    private sealed record SelectedEntries(
        IReadOnlyList<CoverageEntry> Entries,
        string ResolvedSource,
        string? Day);

    private sealed record CachedCatalog(
        DateTime LastWriteUtc,
        long Length,
        CoverageCatalog Catalog);

    private sealed record CachedCalendar(
        string Directory,
        DateTime LastWriteUtc,
        int FileCount,
        string Timezone,
        DateOnly[] TradingDays,
        DateOnly[] NightSessionClosed,
        string[] Sources,
        DateOnly? ReviewedAt);

    private sealed record CalendarDocument(
        int SchemaVersion,
        int Year,
        string? Timezone,
        DateOnly[]? TradingDays,
        DateOnly[]? NightSessionClosed,
        string[]? Sources,
        DateOnly? ReviewedAt);
}
