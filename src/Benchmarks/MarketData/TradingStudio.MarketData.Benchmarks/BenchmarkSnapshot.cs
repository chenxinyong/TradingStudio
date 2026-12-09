namespace TradingStudio.MarketData.Benchmarks;

public readonly record struct BenchmarkSnapshot(
    string InstrumentId,
    string ExchangeId,
    string ActionDay,
    string TradingDay,
    DateTimeOffset ReceivedTime,
    double LastPrice,
    int CumulativeVolume,
    double CumulativeTurnover,
    double BidPrice,
    int BidSize,
    double AskPrice,
    int AskSize,
    double OpenInterest,
    double PreviousSettlementPrice,
    double UpperLimitPrice,
    double LowerLimitPrice,
    string UpdateTime,
    int UpdateMilliseconds);
