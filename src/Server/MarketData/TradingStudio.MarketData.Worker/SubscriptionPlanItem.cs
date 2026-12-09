using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Adapters.Ctp;

namespace TradingStudio.MarketData.Worker;

public sealed record SubscriptionPlanItem(
    CtpInstrument Contract,
    InstrumentDefinition Definition,
    int ShardIndex);
