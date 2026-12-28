namespace TradingStudio.MarketData.Adapters.Ctp;

/// <summary>
/// 快照被拒绝的原因。非交易时段的快照在全市场夜盘订阅中是预期情况，
/// 不应触发连续拒绝计数和重连。
/// </summary>
public enum CtpNormalizationRejection
{
    None = 0,
    UnknownInstrument,
    OutOfSession,
    TradingDayMismatch,
    OutOfOrder,
    DepthEventKeyConflict
}
