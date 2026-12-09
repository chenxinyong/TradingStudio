using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed class CtpSessionConnectionEvents
{
    public Action<ConnectionStateChanged>? StateChanged { get; set; }

    public Action<string>? VolumeBaselineReset { get; set; }
}
