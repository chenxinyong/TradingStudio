using System.Text.Json.Serialization;

namespace TradingStudio.Shared.Contracts.MarketData;

public sealed record ApiProblem(
    string? Type,
    string? Title,
    int Status,
    string? Detail,
    string? Instance,
    string? Code,
    string? TraceId);

public sealed record MarketDepthLevel(decimal Price, long Size);

public sealed record MarketTickSnapshot(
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
    IReadOnlyList<MarketDepthLevel> Bids,
    IReadOnlyList<MarketDepthLevel> Asks,
    int QualityFlags,
    int SchemaVersion);

public sealed record MarketTickPage(
    int SchemaVersion,
    long InstrumentId,
    string? TradingDay,
    string RequestedSource,
    string ResolvedSource,
    string? NextCursor,
    bool HasMore,
    IReadOnlyList<MarketTickSnapshot> Ticks);

public sealed record MarketDataSource(
    string Name,
    string Kind,
    string From,
    string To,
    int TickDepth,
    long Partitions,
    long Rows);

public sealed record MarketCapabilitiesLimits(
    int MaxTickPageSize,
    int MaxInstrumentsPerLatest,
    int MaxInstrumentsPerStream,
    int MaxDepthFiveRangeDays);

public sealed record MarketCapabilities(
    int SchemaVersion,
    DateTimeOffset ServerTime,
    string TradingDay,
    IReadOnlyList<MarketDataSource> Sources,
    IReadOnlyList<string> Resolutions,
    MarketCapabilitiesLimits Limits);

public sealed record MarketInstrument(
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

public sealed record MarketCoverageDay(
    string TradingDay,
    string Source,
    IReadOnlyList<string> Exchanges,
    long TickCount,
    long? ByteCount,
    DateTimeOffset FirstExchangeTime,
    DateTimeOffset LastExchangeTime,
    bool Complete,
    int? QualityFlags);

public sealed record MarketCoverage(
    long? InstrumentId,
    string RequestedSource,
    string ResolvedSource,
    string? From,
    string? To,
    IReadOnlyList<MarketCoverageDay> Days);

public sealed record MarketBar(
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

public sealed record MarketBarList(
    long InstrumentId,
    string RequestedSource,
    string ResolvedSource,
    string Resolution,
    string? TradingDay,
    DateTimeOffset Start,
    DateTimeOffset End,
    IReadOnlyList<MarketBar> Bars);

public sealed record MarketLatestTicks(
    DateTimeOffset ServerTime,
    string TradingDay,
    IReadOnlyList<MarketTickSnapshot> Ticks);

public sealed record MarketTradingCalendar(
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

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ApiProblem))]
[JsonSerializable(typeof(MarketCapabilities))]
[JsonSerializable(typeof(MarketInstrument))]
[JsonSerializable(typeof(MarketInstrument[]))]
[JsonSerializable(typeof(MarketCoverage))]
[JsonSerializable(typeof(MarketTickPage))]
[JsonSerializable(typeof(MarketTickSnapshot))]
[JsonSerializable(typeof(MarketBarList))]
[JsonSerializable(typeof(MarketBar))]
[JsonSerializable(typeof(MarketDepthLevel))]
[JsonSerializable(typeof(MarketCoverageDay))]
[JsonSerializable(typeof(MarketLatestTicks))]
[JsonSerializable(typeof(MarketTradingCalendar))]
public sealed partial class MarketDataJsonContext : JsonSerializerContext
{
}
