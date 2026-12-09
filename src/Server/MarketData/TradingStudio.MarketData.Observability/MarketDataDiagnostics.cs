using System.Diagnostics;

namespace TradingStudio.MarketData.Observability;

public static class MarketDataDiagnostics
{
    public const string SourceName = "TradingStudio.MarketData.Worker";

    public static readonly ActivitySource Source =
        new(SourceName, "1.0.0");
}
