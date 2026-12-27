namespace TradingStudio.Shared.Contracts.Trading;

public enum OrderSide
{
    Buy,
    Sell
}

public enum PositionEffect
{
    Open,
    Close,
    CloseToday,
    CloseYesterday
}

public enum OrderPriceType
{
    Limit,
    Market
}

/// <summary>策略/组合提交给风控与交易执行的订单意图。</summary>
public sealed record OrderIntent(
    string OrderId,
    string AccountId,
    string Exchange,
    string Product,
    string Symbol,
    OrderSide Side,
    PositionEffect PositionEffect,
    OrderPriceType PriceType,
    decimal? LimitPrice,
    int Quantity,
    decimal ContractMultiplier,
    DateTimeOffset CreatedAt,
    string? StrategyId = null,
    string? Reason = null);

/// <summary>风控检查使用的行情快照。</summary>
public sealed record MarketQuoteSnapshot(
    string Exchange,
    string Product,
    string Symbol,
    DateTimeOffset ExchangeTime,
    DateTimeOffset ReceiveTime,
    decimal? LastPrice,
    decimal? BidPrice1,
    decimal? AskPrice1,
    decimal? UpperLimit,
    decimal? LowerLimit);

/// <summary>单合约持仓快照（多空双向记录）。</summary>
public sealed record PositionSnapshot(
    string Symbol,
    int LongQuantity,
    int ShortQuantity,
    int TodayLongQuantity = 0,
    int TodayShortQuantity = 0)
{
    public int NetQuantity => LongQuantity - ShortQuantity;
}

/// <summary>账户资金快照。</summary>
public sealed record AccountSnapshot(
    string AccountId,
    decimal Balance,
    decimal AvailableFunds,
    decimal MarginUsed,
    decimal Equity,
    DateTimeOffset UpdatedAt);
