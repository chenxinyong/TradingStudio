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
    MarketPushMode Mode = MarketPushMode.Latest,
    int Depth = 1);

/// <summary>推送盘口档位。</summary>
public sealed record MarketPushDepthLevel(decimal Price, long Size);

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
    int Flags)
{
    /// <summary>五档买盘，仅在 Depth=5 订阅时填充。</summary>
    public IReadOnlyList<MarketPushDepthLevel>? Bids { get; init; }

    /// <summary>五档卖盘，仅在 Depth=5 订阅时填充。</summary>
    public IReadOnlyList<MarketPushDepthLevel>? Asks { get; init; }
}

public static class MarketTickFlags
{
    public const int Stale = 1;
    public const int Corrected = 2;
    public const int Coalesced = 4;
    public const int Snapshot = 8;
    public const int Replay = 16;
}
