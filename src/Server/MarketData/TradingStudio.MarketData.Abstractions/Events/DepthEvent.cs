namespace TradingStudio.MarketData.Abstractions;

public readonly record struct DepthEvent(
    DepthSide Side,
    int Level,
    decimal Price,
    long Size,
    DepthOperation Operation);
