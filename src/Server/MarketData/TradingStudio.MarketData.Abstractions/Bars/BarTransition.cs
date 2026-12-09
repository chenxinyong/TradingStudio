namespace TradingStudio.MarketData.Abstractions;

public readonly record struct BarTransition(
    bool BarCompleted,
    MarketBar? CompletedBar,
    MarketBar? RevisedBar);
