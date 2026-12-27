namespace TradingStudio.MarketData.Api;

public sealed record MarketDepthLevelResponse(decimal Price, long Size);

public sealed record MarketTickSnapshotResponse(
    long InstrumentId,
    string Exchange,
    string Product,
    string Symbol,
    string TradingDay,
    string BusinessDate,
    DateTimeOffset ExchangeTime,
    DateTimeOffset ReceiveTime,
    long Sequence,
    string Source,
    decimal? LastPrice,
    long? Volume,
    decimal? Turnover,
    decimal? OpenInterest,
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal? PrevClose,
    decimal? PrevSettlement,
    decimal? Settlement,
    decimal? UpperLimit,
    decimal? LowerLimit,
    decimal? AveragePrice,
    IReadOnlyList<MarketDepthLevelResponse> Bids,
    IReadOnlyList<MarketDepthLevelResponse> Asks,
    int QualityFlags,
    int SchemaVersion);

public sealed record MarketTickPageResponse(
    int SchemaVersion,
    long InstrumentId,
    string? TradingDay,
    string RequestedSource,
    string ResolvedSource,
    string? NextCursor,
    bool HasMore,
    IReadOnlyList<MarketTickSnapshotResponse> Ticks);

public sealed record CapabilitySourceResponse(
    string Name,
    string Kind,
    string From,
    string To,
    int TickDepth,
    long Partitions,
    long Rows);

public sealed record CapabilitiesLimitsResponse(
    int MaxTickPageSize,
    int MaxInstrumentsPerLatest,
    int MaxInstrumentsPerStream,
    int MaxDepthFiveRangeDays);

public sealed record CapabilitiesResponse(
    int SchemaVersion,
    DateTimeOffset ServerTime,
    string TradingDay,
    IReadOnlyList<CapabilitySourceResponse> Sources,
    IReadOnlyList<string> Resolutions,
    CapabilitiesLimitsResponse Limits);

public sealed record MarketInstrumentV1Response(
    long InstrumentId,
    string Market,
    string Exchange,
    string Product,
    string Symbol,
    string SourceSymbol,
    string SecurityType,
    string Currency,
    string TradingDay,
    string Source);

public sealed record CoverageDayResponse(
    string TradingDay,
    string Source,
    IReadOnlyList<string> Exchanges,
    long TickCount,
    long? ByteCount,
    DateTimeOffset FirstExchangeTime,
    DateTimeOffset LastExchangeTime,
    bool Complete,
    int? QualityFlags);

public sealed record CoverageResponse(
    long? InstrumentId,
    string RequestedSource,
    string ResolvedSource,
    string? From,
    string? To,
    IReadOnlyList<CoverageDayResponse> Days);

public sealed record HistoricalMarketBarResponse(
    long InstrumentId,
    string Resolution,
    string TradingDay,
    string? SessionId,
    DateTimeOffset Start,
    DateTimeOffset End,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal Volume,
    decimal QuoteVolume,
    long TradeCount,
    decimal? OpenInterest,
    decimal? SettlementPrice,
    bool IsComplete,
    bool IsRegularSession,
    bool HasGap,
    int Revision,
    string Quality,
    int SchemaVersion);

public sealed record TradingCalendarResponse(
    int SchemaVersion,
    string Timezone,
    string From,
    string To,
    string CoveredFrom,
    string CoveredTo,
    IReadOnlyList<string> TradingDays,
    IReadOnlyList<string> NightSessionClosed,
    IReadOnlyList<string> Sources,
    string? ReviewedAt);

public sealed record MarketLatestTicksResponse(
    DateTimeOffset ServerTime,
    string TradingDay,
    IReadOnlyList<MarketTickSnapshotResponse> Ticks);

public sealed record MarketBarV1ListResponse(
    long InstrumentId,
    string RequestedSource,
    string ResolvedSource,
    string Resolution,
    string? TradingDay,
    DateTimeOffset Start,
    DateTimeOffset End,
    IReadOnlyList<HistoricalMarketBarResponse> Bars);
