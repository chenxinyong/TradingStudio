namespace TradingStudio.MarketData.Abstractions;

[Flags]
public enum DataQuality
{
    None = 0,
    Complete = 1,
    Partial = 2,
    Recovered = 4,
    Corrected = 8
}
