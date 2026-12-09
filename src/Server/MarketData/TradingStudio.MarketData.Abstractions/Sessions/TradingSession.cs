namespace TradingStudio.MarketData.Abstractions;

public readonly record struct TradingSession(
    string Id,
    TimeOnly StartTime,
    TimeOnly EndTime,
    bool CrossesMidnight,
    bool IsRegular);
