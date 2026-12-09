namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed record CtpLoginResult(
    string TradingDay,
    int FrontId,
    int SessionId,
    string? MaxOrderReference,
    bool SettlementConfirmed);
