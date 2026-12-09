using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Consumer;

/// <summary>
/// UI/监控使用最新值合并；交易辅助使用原始批量。
/// </summary>
public enum MarketPushMode : byte
{
    Latest = 0,
    Raw = 1
}

/// <summary>
/// SignalR 行情订阅请求。InstrumentIds 为空表示订阅全部可用合约。
/// </summary>
public sealed record MarketSubscription(
    int[]? InstrumentIds,
    MarketEventKind? Kind = null,
    MarketPushMode Mode = MarketPushMode.Latest);

/// <summary>
/// 一次批量推送。IsSnapshot=true 时 Ticks 是订阅时的最新快照。
/// </summary>
public sealed record MarketPushBatch(
    long BatchSequence,
    DateTimeOffset ServerTime,
    bool IsSnapshot,
    MarketTickDto[] Ticks);

/// <summary>
/// 网络行情快照。一条记录对应一次标准化快照，Trade/Quote/State 已合并。
/// </summary>
public sealed record MarketTickDto(
    int InstrumentId,
    long Sequence,
    long ExchangeTimeUnixMs,
    long ReceiveTimeUnixMs,
    decimal? LastPrice,
    long Volume,
    decimal? Turnover,
    decimal? OpenInterest,
    decimal? BidPrice1,
    long? BidSize1,
    decimal? AskPrice1,
    long? AskSize1,
    int Flags);

public static class MarketTickFlags
{
    public const int Stale = 1;
    public const int Corrected = 2;
    public const int Coalesced = 4;
    public const int Snapshot = 8;
    public const int Replay = 16;
}
